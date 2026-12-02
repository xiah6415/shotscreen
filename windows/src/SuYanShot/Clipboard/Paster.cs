using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Text;
using System.Drawing.Imaging;
using SuYanShot.Storage;

namespace SuYanShot.ClipboardHistory;

/// Puts a history entry back on the clipboard and presses Ctrl+V in the app that was in front before the panel opened.
/// Windows needs no permission for this (macOS needs Accessibility); apps running as administrator ignore it.
internal enum ClipboardPasteMode { Original, PlainText, Image, File, Adaptive }

internal static class Paster
{
    /// Returns the clipboard sequence number of the write, so the monitor can ignore it.
    public static uint Write(ClipboardItem item, ClipboardStore store, bool plainText = false)
    {
        var data = new DataObject();
        switch (item.Kind)
        {
            case ClipboardKind.Text:
                data.SetText(item.Text ?? "", TextDataFormat.UnicodeText);
                break;
            case ClipboardKind.RichText:
                data.SetText(item.Text ?? "", TextDataFormat.UnicodeText);
                if (!plainText)
                {
                    if (item.HasRtf && store.Payload(item.Id, "rtf") is byte[] rtf) data.SetData(DataFormats.Rtf, Encoding.UTF8.GetString(rtf));
                    if (item.HasHtml && store.Payload(item.Id, "html") is byte[] html) data.SetData(DataFormats.Html, Encoding.UTF8.GetString(html));
                }
                break;
            case ClipboardKind.Image:
                if (store.Payload(item.Id, "png") is byte[] png)
                {
                    data.SetData("PNG", false, new MemoryStream(png));
                    // Most Windows apps only read the bitmap formats.
                    data.SetImage(new Bitmap(new MemoryStream(png)));
                }
                break;
            case ClipboardKind.File:
                var files = new StringCollection();
                files.AddRange((item.FilePaths ?? new()).ToArray());
                data.SetFileDropList(files);
                break;
        }
        System.Windows.Forms.Clipboard.SetDataObject(data, copy: true, retryTimes: 5, retryDelay: 100);
        return ClipboardMonitor.GetClipboardSequenceNumber();
    }

    public static uint WriteConverted(ClipboardItem item, ClipboardStore store, ClipboardPasteMode mode)
    {
        using var transfer = PrepareConversion(item, store, mode);
        System.Windows.Forms.Clipboard.SetDataObject(transfer.Data, copy: true, retryTimes: 5, retryDelay: 100);
        return ClipboardMonitor.GetClipboardSequenceNumber();
    }

    public static bool CanPasteAsImage(ClipboardItem item) => item.Kind == ClipboardKind.File
        && item.FilePaths is { Count: 1 } files && ImageExtensions.Contains(Path.GetExtension(files[0]));

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic" };

    // Prepare every representation before writing; conversion failures leave the clipboard untouched.
    internal static ClipboardTransfer PrepareConversion(ClipboardItem item, ClipboardStore store,
        ClipboardPasteMode mode, string? exportDirectory = null)
    {
        if (mode is not (ClipboardPasteMode.Image or ClipboardPasteMode.File or ClipboardPasteMode.Adaptive))
            throw new ArgumentException("Not a conversion mode", nameof(mode));
        byte[] png;
        string path;
        if (item.Kind == ClipboardKind.Image && mode != ClipboardPasteMode.Image)
        {
            png = store.Payload(item.Id, "png") ?? throw new IOException("原始圖片已不存在。");
            using var validation = DecodeImage(png);
            var directory = Path.Combine(exportDirectory ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SuYanShot", "ClipboardExports"),
                item.Id.ToString("N"));
            Directory.CreateDirectory(directory);
            path = Path.Combine(directory, ImageExporter.DefaultFilename(item.CreatedAt.LocalDateTime));
            if (!File.Exists(path))
            {
                var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
                try { File.WriteAllBytes(temporary, png); File.Move(temporary, path, overwrite: true); }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }
        else if (CanPasteAsImage(item) && mode != ClipboardPasteMode.File)
        {
            path = item.FilePaths![0];
            using var image = DecodeImage(File.ReadAllBytes(path));
            using var stream = new MemoryStream();
            image.Save(stream, ImageFormat.Png);
            png = stream.ToArray();
        }
        else throw new IOException("一次支援一個靜態圖片檔，請確認原始圖片仍存在且可讀取。");

        return new ClipboardTransfer(png, path, mode);
    }

    private static Bitmap DecodeImage(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var source = Image.FromStream(stream, useEmbeddedColorManagement: true, validateImageData: true);
        if (source.FrameDimensionsList.Any(id => source.GetFrameCount(new FrameDimension(id)) > 1))
            throw new IOException("貼上為圖片一次支援一個靜態圖片檔。");
        if (source.PropertyIdList.Contains(0x112))
        {
            var orientation = source.GetPropertyItem(0x112)?.Value;
            var transform = orientation is { Length: >= 2 } ? BitConverter.ToUInt16(orientation, 0) : 1;
            source.RotateFlip(transform switch
            {
                2 => RotateFlipType.RotateNoneFlipX, 3 => RotateFlipType.Rotate180FlipNone,
                4 => RotateFlipType.Rotate180FlipX, 5 => RotateFlipType.Rotate90FlipX,
                6 => RotateFlipType.Rotate90FlipNone, 7 => RotateFlipType.Rotate270FlipX,
                8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone,
            });
        }
        var copy = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(copy);
        graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        graphics.DrawImage(source, new Rectangle(0, 0, copy.Width, copy.Height));
        return copy;
    }

    internal sealed class ClipboardTransfer : IDisposable
    {
        public DataObject Data { get; } = new();
        private readonly MemoryStream? pngStream;
        private readonly Bitmap? bitmap;
        internal ClipboardTransfer(byte[] png, string path, ClipboardPasteMode mode)
        {
            // Alternate formats on a single DataObject, not two attachments.
            if (mode is ClipboardPasteMode.Image or ClipboardPasteMode.Adaptive)
            {
                pngStream = new MemoryStream(png);
                bitmap = DecodeImage(png);
                Data.SetData("PNG", false, pngStream);
                Data.SetImage(bitmap);
            }
            if (mode is ClipboardPasteMode.File or ClipboardPasteMode.Adaptive)
                Data.SetFileDropList(new StringCollection { path });
        }
        public void Dispose() { bitmap?.Dispose(); pngStream?.Dispose(); }
    }

    /// Brings back the previous window and synthesizes Ctrl+V, releasing any modifier still held from the panel's shortcut.
    public static void PasteInto(IntPtr window)
    {
        if (window != IntPtr.Zero) SetForegroundWindow(window);
        var inputs = new List<INPUT>();
        foreach (var held in new ushort[] { VK_SHIFT, VK_MENU, VK_LWIN, VK_RWIN })
            if ((GetAsyncKeyState(held) & 0x8000) != 0) inputs.Add(Key(held, up: true));
        inputs.Add(Key(VK_CONTROL, up: false));
        inputs.Add(Key(VK_V, up: false));
        inputs.Add(Key(VK_V, up: true));
        inputs.Add(Key(VK_CONTROL, up: true));
        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }

    private const ushort VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_V = 0x56;
    private const uint INPUT_KEYBOARD = 1, KEYEVENTF_KEYUP = 0x0002;

    private static INPUT Key(ushort vk, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? KEYEVENTF_KEYUP : 0 } },
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    // The union must be as large as its largest member (MOUSEINPUT) or SendInput rejects the size.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
