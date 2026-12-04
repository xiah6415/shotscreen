using System.Diagnostics;
using System.Drawing.Drawing2D;
using SuYanShot.Annotations;
using SuYanShot.Native;
using SuYanShot.Recording;

namespace SuYanShot.UI;

/// Preview card for a finished recording, bottom-right like the screenshot card (as on macOS): first frame and length;
/// hover for 在檔案總管顯示 / 複製影片檔 / 轉成 GIF; drag it out as the .mp4 file; double-click plays it.
internal sealed class RecordingPreview : Form
{
    private const int CardWidth = 260;
    private const int CardHeight = 160;
    private const int CardMargin = 16;
    private const int AutoDismissMs = 10_000;

    private enum Button { None, Reveal, Copy, Gif, Close }

    private readonly string path;
    private readonly System.Windows.Forms.Timer dismissTimer = new() { Interval = AutoDismissMs };
    private readonly System.Windows.Forms.Timer hoverTimer = new() { Interval = 150 };
    private Bitmap? poster;
    private TimeSpan duration;
    private bool hovering;
    private string? feedback;
    private double? converting;
    private Point? dragStart;

    public RecordingPreview(string path, Screen screen)
    {
        this.path = path;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(32, 32, 32);
        Text = "拾光 錄影";
        var scale = NativeMethods.DpiOf(screen) / 96f;
        var size = new Size((int)(CardWidth * scale), (int)(CardHeight * scale));
        var area = screen.WorkingArea;
        var margin = (int)(CardMargin * scale);
        Bounds = new Rectangle(area.Right - size.Width - margin, area.Bottom - size.Height - margin, size.Width, size.Height);

        dismissTimer.Tick += (_, _) => { if (!hovering && converting == null) Close(); };
        hoverTimer.Tick += (_, _) =>
        {
            var inside = Bounds.Contains(Cursor.Position);
            if (inside == hovering) return;
            hovering = inside;
            if (!inside) { dismissTimer.Stop(); dismissTimer.Start(); }
            Invalidate();
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)(NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ExcludeFromCapture(Handle);
        using var shape = AnnotationRenderer.RoundedRect(new RectangleF(0, 0, Width, Height), S(12));
        Region = new Region(shape);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        dismissTimer.Start();
        hoverTimer.Start();
        try
        {
            duration = await VideoFile.Duration(path);
            poster = await VideoFile.Frame(path, TimeSpan.Zero, Width * 2);
            if (IsDisposed) { poster.Dispose(); poster = null; return; }
            Invalidate();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The card still works without a poster.
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        dismissTimer.Dispose();
        hoverTimer.Dispose();
        poster?.Dispose();
        base.OnFormClosed(e);
    }

    private float S(float value) => value * DeviceDpi / 96f;

    private Rectangle ButtonRect(Button button)
    {
        var w = (int)S(44);
        var h = (int)S(36);
        var gap = (int)S(8);
        var y = Height / 2 - h / 2;
        var close = (int)S(22);
        return button switch
        {
            Button.Reveal => new Rectangle(Width / 2 - w / 2 - w - gap, y, w, h),
            Button.Copy => new Rectangle(Width / 2 - w / 2, y, w, h),
            Button.Gif => new Rectangle(Width / 2 + w / 2 + gap, y, w, h),
            Button.Close => new Rectangle((int)S(8), (int)S(8), close, close),
            _ => Rectangle.Empty,
        };
    }

    private bool ShowsButtons => hovering && feedback == null && converting == null;

    private Button HitTest(Point p)
    {
        if (!ShowsButtons) return Button.None;
        foreach (var button in new[] { Button.Close, Button.Reveal, Button.Copy, Button.Gif })
            if (ButtonRect(button).Contains(p)) return button;
        return Button.None;
    }

    private static readonly Dictionary<Button, string> Hints = new()
    {
        [Button.Reveal] = "在檔案總管顯示",
        [Button.Copy] = "複製影片檔",
        [Button.Gif] = "轉成 GIF",
    };

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var glyphs = IconFont(S(15));

        if (poster != null)
        {
            var scale = Math.Min(Width / (float)poster.Width, Height / (float)poster.Height);
            var drawn = new SizeF(poster.Width * scale, poster.Height * scale);
            g.DrawImage(poster, new RectangleF((Width - drawn.Width) / 2, (Height - drawn.Height) / 2, drawn.Width, drawn.Height));
        }
        else
        {
            using var big = IconFont(S(30));
            Centered(g, "", big, Brushes.Gray, ClientRectangle); // video
        }

        // Duration badge, bottom-left.
        using (var font = new Font("Segoe UI Semibold", S(11), GraphicsUnit.Pixel))
        using (var small = IconFont(S(10)))
        {
            var text = $"{(int)duration.TotalMinutes}:{duration.Seconds:00}";
            var textSize = g.MeasureString(text, font);
            var badge = new RectangleF(S(8), Height - S(8) - S(20), textSize.Width + S(26), S(20));
            using (var shade = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
            using (var shape = AnnotationRenderer.RoundedRect(badge, S(10)))
                g.FillPath(shade, shape);
            g.DrawString("", small, Brushes.White, badge.X + S(6), badge.Y + S(5));
            g.DrawString(text, font, Brushes.White, badge.X + S(20), badge.Y + (badge.Height - textSize.Height) / 2);
        }

        if (hovering || feedback != null || converting != null)
        {
            using var shade = new SolidBrush(Color.FromArgb(115, 0, 0, 0));
            g.FillRectangle(shade, ClientRectangle);
        }

        using var label = new Font("Microsoft JhengHei UI", S(13), FontStyle.Bold, GraphicsUnit.Pixel);
        if (converting is double progress)
        {
            Centered(g, $"轉成 GIF 中… {progress:P0}", label, Brushes.White, ClientRectangle);
        }
        else if (feedback != null)
        {
            Centered(g, "✓ " + feedback, label, Brushes.White, ClientRectangle);
        }
        else if (hovering)
        {
            foreach (var (button, glyph) in new[] { (Button.Reveal, ""), (Button.Copy, ""), (Button.Gif, "") })
            {
                var rect = ButtonRect(button);
                using (var fill = new SolidBrush(Color.FromArgb(235, 250, 250, 250)))
                using (var shape = AnnotationRenderer.RoundedRect(rect, S(9)))
                    g.FillPath(fill, shape);
                using var ink = new SolidBrush(Color.FromArgb(25, 25, 25));
                Centered(g, glyph, glyphs, ink, rect);
            }
            var close = ButtonRect(Button.Close);
            using (var dark = new SolidBrush(Color.FromArgb(140, 0, 0, 0)))
                g.FillEllipse(dark, close);
            using var x = IconFont(S(9));
            Centered(g, "", x, Brushes.White, close);
            if (hoveredButton is Button hovered && Hints.TryGetValue(hovered, out var hint))
            {
                using var small = new Font("Microsoft JhengHei UI", S(11), GraphicsUnit.Pixel);
                var r = ButtonRect(hovered);
                Centered(g, hint, small, Brushes.White, new RectangleF(0, r.Bottom + S(4), Width, S(18)));
            }
        }
    }

    private Button? hoveredButton;

    private static void Centered(Graphics g, string text, Font font, Brush brush, RectangleF rect)
    {
        var size = g.MeasureString(text, font);
        g.DrawString(text, font, brush, rect.X + (rect.Width - size.Width) / 2, rect.Y + (rect.Height - size.Height) / 2);
    }

    private static Font IconFont(float pixels)
    {
        var font = new Font("Segoe Fluent Icons", pixels, GraphicsUnit.Pixel);
        if (font.Name == "Segoe Fluent Icons") return font;
        font.Dispose();
        return new Font("Segoe MDL2 Assets", pixels, GraphicsUnit.Pixel);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && HitTest(e.Location) == Button.None) dragStart = e.Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var hit = HitTest(e.Location);
        Cursor = hit == Button.None ? Cursors.Default : Cursors.Hand;
        var hovered = hit == Button.None ? (Button?)null : hit;
        if (hovered != hoveredButton) { hoveredButton = hovered; Invalidate(); }
        if (dragStart is not Point start || e.Button != MouseButtons.Left) return;
        var threshold = SystemInformation.DragSize;
        if (Math.Abs(e.X - start.X) < threshold.Width && Math.Abs(e.Y - start.Y) < threshold.Height) return;
        dragStart = null;
        var data = new DataObject();
        data.SetFileDropList(new System.Collections.Specialized.StringCollection { path });
        if (DoDragDrop(data, DragDropEffects.Copy) != DragDropEffects.None) Close();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        dragStart = null;
        if (e.Button != MouseButtons.Left) return;
        switch (HitTest(e.Location))
        {
            case Button.Reveal:
                Reveal(path);
                break;
            case Button.Copy:
                // The file itself, so it pastes into Explorer, chat apps and mail.
                Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { path });
                Flash("已複製影片檔");
                break;
            case Button.Gif:
                _ = MakeGif();
                break;
            case Button.Close:
                Close();
                break;
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (HitTest(e.Location) != Button.None) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { }
    }

    private static void Reveal(string file) => Process.Start("explorer.exe", $"/select,\"{file}\"");

    private async Task MakeGif()
    {
        if (converting != null) return;
        converting = 0;
        Invalidate();
        try
        {
            var gif = await GifExporter.Export(path, progress: new Progress<double>(value => { converting = value; if (!IsDisposed) Invalidate(); }));
            converting = null;
            Flash("GIF 已存好");
            Reveal(gif);
        }
        catch (Exception ex)
        {
            converting = null;
            Invalidate();
            MessageBox.Show($"GIF 轉檔失敗：{ex.Message}", "拾光", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        dismissTimer.Stop();
        dismissTimer.Start();
    }

    private void Flash(string message)
    {
        feedback = message;
        Invalidate();
        var timer = new System.Windows.Forms.Timer { Interval = 1200 };
        timer.Tick += (_, _) =>
        {
            timer.Dispose();
            if (IsDisposed || feedback != message) return;
            feedback = null;
            Invalidate();
        };
        timer.Start();
    }
}
