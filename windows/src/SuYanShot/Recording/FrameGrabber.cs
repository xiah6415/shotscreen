using System.Buffers;
using System.Runtime.InteropServices;

namespace SuYanShot.Recording;

/// Copies a rectangle of the screen into a bottom-up 32-bit DIB, which is exactly the row order Media Foundation expects,
/// so frames go to the encoder without flipping. Our own HUD windows are excluded from capture by the system.
/// A source larger than the output size is scaled down while copying.
internal sealed class FrameGrabber : IDisposable
{
    private readonly IntPtr screenDc;
    private readonly IntPtr memoryDc;
    private readonly IntPtr bitmap;
    private readonly IntPtr oldBitmap;
    private readonly IntPtr bits;
    private readonly Dictionary<IntPtr, Point> hotspots = new();

    public Size Size { get; }
    public bool ShowsCursor { get; set; } = true;

    public FrameGrabber(Size size)
    {
        Size = size;
        screenDc = GetDC(IntPtr.Zero);
        memoryDc = CreateCompatibleDC(screenDc);
        var header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = size.Width,
            biHeight = size.Height, // positive: bottom-up
            biPlanes = 1,
            biBitCount = 32,
        };
        bitmap = CreateDIBSection(screenDc, ref header, 0, out bits, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero) throw new InvalidOperationException("無法建立畫面緩衝區");
        oldBitmap = SelectObject(memoryDc, bitmap);
        SetStretchBltMode(memoryDc, 4 /* HALFTONE */);
    }

    public int ByteCount => Size.Width * Size.Height * 4;

    /// Captures <paramref name="source"/> (screen pixels) and returns the pixels in an ArrayPool array of at least
    /// <see cref="ByteCount"/> bytes, bottom row first.
    public byte[] Grab(Rectangle source)
    {
        const int SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;
        if (source.Size == Size)
            BitBlt(memoryDc, 0, 0, Size.Width, Size.Height, screenDc, source.X, source.Y, SRCCOPY | CAPTUREBLT);
        else
            StretchBlt(memoryDc, 0, 0, Size.Width, Size.Height, screenDc, source.X, source.Y, source.Width, source.Height, SRCCOPY | CAPTUREBLT);
        if (ShowsCursor) DrawCursor(source);
        GdiFlush();
        var pixels = ArrayPool<byte>.Shared.Rent(ByteCount);
        Marshal.Copy(bits, pixels, 0, ByteCount);
        return pixels;
    }

    private void DrawCursor(Rectangle source)
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref info) || (info.flags & 1 /* CURSOR_SHOWING */) == 0 || info.hCursor == IntPtr.Zero) return;
        if (!hotspots.TryGetValue(info.hCursor, out var hotspot))
        {
            if (GetIconInfo(info.hCursor, out var icon))
            {
                hotspot = new Point(icon.xHotspot, icon.yHotspot);
                if (icon.hbmMask != IntPtr.Zero) DeleteObject(icon.hbmMask);
                if (icon.hbmColor != IntPtr.Zero) DeleteObject(icon.hbmColor);
            }
            hotspots[info.hCursor] = hotspot;
        }
        double scaleX = Size.Width / (double)source.Width, scaleY = Size.Height / (double)source.Height;
        var x = (int)Math.Round((info.ptScreenPos.X - hotspot.X - source.X) * scaleX);
        var y = (int)Math.Round((info.ptScreenPos.Y - hotspot.Y - source.Y) * scaleY);
        if (x > Size.Width || y > Size.Height) return;
        // 0, 0 = the cursor's own size; scaled recordings get a proportionally smaller cursor.
        var size = scaleX < 0.99 ? (int)Math.Round(32 * scaleX) : 0;
        DrawIconEx(memoryDc, x, y, info.hCursor, size, size, 0, IntPtr.Zero, 0x0003 /* DI_NORMAL */);
    }

    public void Dispose()
    {
        SelectObject(memoryDc, oldBitmap);
        DeleteObject(bitmap);
        DeleteDC(memoryDc);
        ReleaseDC(IntPtr.Zero, screenDc);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public Native.NativeMethods.POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon, int cx, int cy, int step, IntPtr brush, int flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER header, int usage, out IntPtr bits, IntPtr section, int offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, int rop);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
}
