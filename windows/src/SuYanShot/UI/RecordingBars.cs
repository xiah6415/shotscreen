using System.Drawing.Drawing2D;
using SuYanShot.Annotations;
using SuYanShot.Native;
using SuYanShot.Recording;

namespace SuYanShot.UI;

/// Shared look for the recording bars: a dark rounded bar of painted buttons, topmost and excluded from capture
/// (so it never appears in the video), placed under the recorded region like on macOS.
internal abstract class RecordingBarBase : Form
{
    protected sealed record Button(string Id, RectangleF Bounds, string Hint);

    private readonly bool activates;
    protected readonly List<Button> Buttons = new();
    protected string? Hovered;

    protected RecordingBarBase(Size logicalSize, Rectangle? region, Screen screen, bool activates)
    {
        this.activates = activates;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(36, 36, 38);
        KeyPreview = true;
        Text = "拾光 錄影";
        var scale = NativeMethods.DpiOf(screen) / 96f;
        var size = new Size((int)(logicalSize.Width * scale), (int)(logicalSize.Height * scale));
        Bounds = new Rectangle(Place(size, region, screen, (int)(14 * scale)), size);
    }

    /// Under the region if there is room, else above, else inside its bottom edge; bottom-centre for a whole screen.
    internal static Point Place(Size size, Rectangle? region, Screen screen, int gap)
    {
        var area = screen.WorkingArea;
        Point origin;
        if (region is Rectangle r)
        {
            origin = new Point(r.X + r.Width / 2 - size.Width / 2, r.Bottom + gap);
            if (origin.Y + size.Height > area.Bottom - 8) origin.Y = r.Top - size.Height - gap;
            if (origin.Y < area.Top + 8) origin.Y = r.Bottom - size.Height - gap;
        }
        else
        {
            origin = new Point(area.X + area.Width / 2 - size.Width / 2, area.Bottom - size.Height - 24);
        }
        origin.X = Math.Clamp(origin.X, area.Left + 8, Math.Max(area.Left + 8, area.Right - size.Width - 8));
        return origin;
    }

    protected float S(float value) => value * DeviceDpi / 96f;

    protected override bool ShowWithoutActivation => !activates;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)NativeMethods.WS_EX_TOOLWINDOW;
            if (!activates) cp.ExStyle |= (int)NativeMethods.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ExcludeFromCapture(Handle);
        using var path = AnnotationRenderer.RoundedRect(new RectangleF(0, 0, Width, Height), S(12));
        Region = new Region(path);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;
        if (!activates && m.Msg == WM_MOUSEACTIVATE)
        {
            m.Result = MA_NOACTIVATE;
            return;
        }
        base.WndProc(ref m);
    }

    protected abstract void PaintBar(Graphics g);
    protected abstract void Clicked(string id, Point location);

    private readonly ToolTip tip = new() { InitialDelay = 400 };

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var hit = Buttons.FirstOrDefault(b => b.Bounds.Contains(e.Location));
        if (hit?.Id == Hovered) return;
        Hovered = hit?.Id;
        Cursor = hit != null ? Cursors.Hand : Cursors.Default;
        tip.SetToolTip(this, hit?.Hint ?? "");
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        Hovered = null;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (Buttons.FirstOrDefault(b => b.Bounds.Contains(e.Location)) is Button button) Clicked(button.Id, e.Location);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        Buttons.Clear();
        PaintBar(g);
    }

    protected Font TextFont(float size = 12, FontStyle style = FontStyle.Regular) => new("Microsoft JhengHei UI", S(size), style, GraphicsUnit.Pixel);

    protected Font IconFont(float size = 14)
    {
        var font = new Font("Segoe Fluent Icons", S(size), GraphicsUnit.Pixel);
        if (font.Name == "Segoe Fluent Icons") return font;
        font.Dispose();
        return new Font("Segoe MDL2 Assets", S(size), GraphicsUnit.Pixel);
    }

    /// A pill with an optional icon and title; returns its width.
    protected float Pill(Graphics g, string id, float x, string? icon, string? title, string hint, Color fill, Color ink, float? fixedWidth = null)
    {
        using var font = TextFont(12, FontStyle.Bold);
        using var glyphs = IconFont(13);
        var height = S(30);
        var titleWidth = title != null ? g.MeasureString(title, font).Width : 0;
        var width = fixedWidth ?? S(12) + (icon != null ? S(18) : 0) + titleWidth + S(10);
        var rect = new RectangleF(x, (Height - height) / 2, width, height);
        Buttons.Add(new Button(id, rect, hint));
        using (var brush = new SolidBrush(Hovered == id ? ControlPaint.Light(fill, 0.25f) : fill))
        using (var path = AnnotationRenderer.RoundedRect(rect, height / 2))
            g.FillPath(brush, path);
        using var inkBrush = new SolidBrush(ink);
        var content = (icon != null ? S(18) : 0) + titleWidth;
        var cx = rect.X + (rect.Width - content) / 2;
        if (icon != null)
        {
            var size = g.MeasureString(icon, glyphs);
            g.DrawString(icon, glyphs, inkBrush, cx - S(2), rect.Y + (rect.Height - size.Height) / 2 + S(1));
            cx += S(18);
        }
        if (title != null)
        {
            var size = g.MeasureString(title, font);
            g.DrawString(title, font, inkBrush, cx, rect.Y + (rect.Height - size.Height) / 2);
        }
        return width;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tip.Dispose();
        base.Dispose(disposing);
    }

    protected static readonly Color Neutral = Color.FromArgb(64, 64, 68);
    protected static readonly Color Accent = Color.FromArgb(10, 132, 255);
    protected static readonly Color Red = Color.FromArgb(255, 59, 48);
    protected static readonly Color Muted = Color.FromArgb(150, 150, 155);
}

/// A click-through dashed red border just outside the recorded region (dimmer before recording starts).
internal sealed class RecordingBorder : Form
{
    private readonly bool pending;

    public RecordingBorder(Rectangle region, bool pending)
    {
        this.pending = pending;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.Magenta;
        TransparencyKey = Color.Magenta;
        var inset = (int)(4 * NativeMethods.DpiOf(Screen.FromRectangle(region)) / 96f);
        Bounds = Rectangle.Inflate(region, inset, inset);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)(NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE) | 0x00080000 | 0x00000020; // layered, transparent
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ExcludeFromCapture(Handle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var scale = DeviceDpi / 96f;
        using var pen = new Pen(pending ? Color.FromArgb(200, 120, 120) : Color.FromArgb(255, 59, 48), 2 * scale) { DashStyle = DashStyle.Dash };
        var inset = 1.5f * scale;
        e.Graphics.DrawRectangle(pen, inset, inset, Width - inset * 2 - 1, Height - inset * 2 - 1);
    }
}

/// Before recording: 系統聲音 · source · 麥克風, then 取消 / 開始錄影 (Enter starts, Esc cancels), as on macOS.
internal sealed class RecordingStartBar : RecordingBarBase
{
    private readonly RecordingSettings settings;
    private readonly string? windowAppName;
    private readonly RecordingBorder? border;
    private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal RecordingStartBar(Rectangle? region, Screen screen, RecordingSettings settings, string? windowAppName)
        : base(new Size(600, 52), region, screen, activates: true)
    {
        this.settings = settings;
        this.windowAppName = windowAppName;
        if (region is Rectangle r) border = new RecordingBorder(r, pending: true);
        settings.Changed += Invalidate;
    }

    /// Shows the bar; true when the user starts recording, false when cancelled.
    /// <paramref name="windowAppName"/> switches the sound source menu to "this window's app / all sound".
    public static Task<bool> Ask(Rectangle? region, Screen screen, RecordingSettings settings, string? windowAppName = null)
    {
        var bar = new RecordingStartBar(region, screen, settings, windowAppName);
        bar.border?.Show();
        bar.Show();
        bar.Activate();
        NativeMethods.SetForegroundWindow(bar.Handle);
        return bar.completion.Task;
    }

    private bool closing;

    private void Finish(bool start)
    {
        // Close raises OnFormClosed synchronously, which calls Finish(false). Commit the user's choice first.
        // Async continuations keep countdown/startup out of the old form's closing event stack.
        if (!completion.TrySetResult(start)) return;
        settings.Changed -= Invalidate;
        border?.Close();
        if (!closing) Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        closing = true;
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Finish(false);
        base.OnFormClosed(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Enter: Finish(true); return true;
            case Keys.Escape: Finish(false); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private string SourceTitle
    {
        get
        {
            if (windowAppName != null) return settings.WindowAudioFromAppOnly ? $"只錄 {windowAppName}" : "所有聲音";
            return settings.AudioApp is string app ? $"只錄 {RunningApp.DisplayName(app)}" : "所有聲音";
        }
    }

    protected override void PaintBar(Graphics g)
    {
        var on =Color.FromArgb(40, 70, 110);
        var x = S(12);
        x += Pill(g, "system", x, settings.SystemAudio ? "" : "", "系統聲音", "錄下電腦播放的聲音",
                  settings.SystemAudio ? on : Neutral, settings.SystemAudio ? Color.FromArgb(120, 180, 255) : Muted) + S(6);
        var title = SourceTitle;
        if (title.Length > 14) title = title[..13] + "…";
        x += Pill(g, "source", x, "", title + " ▾", "選擇要錄誰的聲音", Neutral, settings.SystemAudio ? Color.White : Muted) + S(6);
        Pill(g, "mic", x, settings.Microphone ? "" : "", "麥克風", "錄下你的聲音",
             settings.Microphone ? on : Neutral, settings.Microphone ? Color.FromArgb(120, 180, 255) : Muted);

        var startWidth = S(108);
        var start = Width - S(12) - startWidth;
        Pill(g, "start", start, "", "開始錄影", "開始錄影（Enter）", Red, Color.White, startWidth);
        Pill(g, "cancel", start - S(8) - S(64), null, "取消", "取消（Esc）", Neutral, Color.White, S(64));
    }

    protected override void Clicked(string id, Point location)
    {
        switch (id)
        {
            case "start": Finish(true); break;
            case "cancel": Finish(false); break;
            case "system": settings.SystemAudio = !settings.SystemAudio; break;
            case "mic": settings.Microphone = !settings.Microphone; break;
            case "source" when settings.SystemAudio: ShowSourceMenu(location); break;
        }
    }

    private void ShowSourceMenu(Point location)
    {
        var menu = new ContextMenuStrip();
        if (windowAppName != null)
        {
            menu.Items.Add(new ToolStripMenuItem($"只錄 {windowAppName}", null, (_, _) => settings.WindowAudioFromAppOnly = true) { Checked = settings.WindowAudioFromAppOnly });
            menu.Items.Add(new ToolStripMenuItem("所有聲音", null, (_, _) => settings.WindowAudioFromAppOnly = false) { Checked = !settings.WindowAudioFromAppOnly });
        }
        else
        {
            menu.Items.Add(new ToolStripMenuItem("所有聲音", null, (_, _) => settings.AudioApp = null) { Checked = settings.AudioApp == null });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("只錄這個 App 的聲音") { Enabled = false });
            foreach (var app in RunningApp.Current())
            {
                var name = app.ProcessName;
                menu.Items.Add(new ToolStripMenuItem(app.Name, null, (_, _) => settings.AudioApp = name)
                { Checked = string.Equals(settings.AudioApp, name, StringComparison.OrdinalIgnoreCase) });
            }
        }
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(this, location);
    }
}

/// While recording: elapsed time, 暫停 / 繼續, 丟掉 and 停止 (the border is shown separately). Never takes focus.
internal sealed class RecordingHud : RecordingBarBase
{
    private readonly Func<TimeSpan> elapsed;
    private readonly Action<bool> onPause;
    private readonly Action onStop;
    private readonly Action onCancel;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    private readonly RecordingBorder? border;
    private bool paused;
    private int ticks;

    public RecordingHud(Rectangle? region, Screen screen, Func<TimeSpan> elapsed, Action<bool> onPause, Action onStop, Action onCancel)
        : base(new Size(330, 48), region, screen, activates: false)
    {
        this.elapsed = elapsed;
        this.onPause = onPause;
        this.onStop = onStop;
        this.onCancel = onCancel;
        if (region is Rectangle r) border = new RecordingBorder(r, pending: false);
        timer.Tick += (_, _) => { ticks++; Invalidate(); };
    }

    public new void Show()
    {
        border?.Show();
        base.Show();
        timer.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Dispose();
        border?.Close();
        base.OnFormClosed(e);
    }

    // Drag the bar by its background, like the macOS panel.
    private Point? grab;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && !Buttons.Any(b => b.Bounds.Contains(e.Location))) grab = e.Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (grab is Point start && e.Button == MouseButtons.Left)
        {
            Location = new Point(Location.X + e.X - start.X, Location.Y + e.Y - start.Y);
            return;
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var wasDragging = grab != null;
        grab = null;
        if (!wasDragging) base.OnMouseUp(e);
    }

    internal static string Format(TimeSpan time)
    {
        var total = (int)time.TotalSeconds;
        return $"{total / 60:00}:{total % 60:00}";
    }

    protected override void PaintBar(Graphics g)
    {
        var dotOn = paused || ticks % 4 < 2;
        using (var dot = new SolidBrush(Color.FromArgb(dotOn ? 255 : 90, paused ? Color.FromArgb(255, 159, 10) : Red)))
            g.FillEllipse(dot, S(14), Height / 2f - S(5), S(10), S(10));
        using (var font = TextFont(14, FontStyle.Bold))
        {
            var text = paused ? $"已暫停 {Format(elapsed())}" : Format(elapsed());
            var size = g.MeasureString(text, font);
            g.DrawString(text, font, Brushes.White, S(32), (Height - size.Height) / 2);
        }
        var stopWidth = S(76);
        var stop = Width - S(10) - stopWidth;
        Pill(g, "stop", stop, "", "停止", "停止並存檔", Red, Color.White, stopWidth);
        Pill(g, "cancel", stop - S(6) - S(36), "", null, "取消並丟掉這段錄影", Neutral, Color.White, S(36));
        Pill(g, "pause", stop - S(12) - S(72), paused ? "" : "", null, paused ? "繼續錄影" : "暫停錄影", Neutral, Color.White, S(36));
    }

    protected override void Clicked(string id, Point location)
    {
        switch (id)
        {
            case "pause":
                paused = !paused;
                onPause(paused);
                Invalidate();
                break;
            case "stop": onStop(); break;
            case "cancel": onCancel(); break;
        }
    }
}
