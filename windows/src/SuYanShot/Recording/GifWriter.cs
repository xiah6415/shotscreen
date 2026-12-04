using System.Drawing.Imaging;

namespace SuYanShot.Recording;

/// A small animated-GIF writer (GIF89a, looping, a 256-colour median-cut palette per frame, LZW compressed).
/// Windows' own GIF encoder only takes paletted frames, so the palette and compression are done here.
internal sealed class GifWriter : IDisposable
{
    private readonly Stream stream;
    private readonly int width;
    private readonly int height;
    private bool finished;

    public GifWriter(Stream stream, int width, int height)
    {
        this.stream = stream;
        this.width = width;
        this.height = height;
        Write("GIF89a"u8);
        WriteUInt16(width);
        WriteUInt16(height);
        stream.WriteByte(0x00); // no global colour table
        stream.WriteByte(0);    // background colour
        stream.WriteByte(0);    // pixel aspect ratio
        // NETSCAPE2.0 application extension: loop forever.
        Write(new byte[] { 0x21, 0xFF, 0x0B });
        Write("NETSCAPE2.0"u8);
        Write(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 });
    }

    /// Adds a frame shown for <paramref name="delayCentiseconds"/>. The bitmap must be the GIF's size.
    public void AddFrame(Bitmap frame, int delayCentiseconds)
    {
        if (frame.Width != width || frame.Height != height) throw new ArgumentException("Frame size differs from the GIF", nameof(frame));
        var pixels = ReadPixels(frame);
        var (palette, indices) = Quantize(pixels);

        // Graphic control extension: delay, no transparency, dispose "do not dispose".
        Write(new byte[] { 0x21, 0xF9, 0x04, 0x04 });
        WriteUInt16(Math.Clamp(delayCentiseconds, 2, 65535));
        Write(new byte[] { 0x00, 0x00 });

        // Image descriptor with a 256-entry local colour table.
        stream.WriteByte(0x2C);
        WriteUInt16(0);
        WriteUInt16(0);
        WriteUInt16(width);
        WriteUInt16(height);
        stream.WriteByte(0x87); // local table, 2^(7+1) = 256 entries
        var table = new byte[256 * 3];
        for (var i = 0; i < palette.Length; i++)
        {
            table[i * 3] = (byte)(palette[i] >> 16);
            table[i * 3 + 1] = (byte)(palette[i] >> 8);
            table[i * 3 + 2] = (byte)palette[i];
        }
        Write(table);
        Lzw.Encode(indices, stream);
    }

    public void Finish()
    {
        if (finished) return;
        finished = true;
        stream.WriteByte(0x3B);
        stream.Flush();
    }

    public void Dispose() => Finish();

    private void Write(ReadOnlySpan<byte> bytes) => stream.Write(bytes);

    private void WriteUInt16(int value)
    {
        stream.WriteByte((byte)value);
        stream.WriteByte((byte)(value >> 8));
    }

    /// 0xRRGGBB per pixel, top row first.
    private static int[] ReadPixels(Bitmap frame)
    {
        var data = frame.LockBits(new Rectangle(0, 0, frame.Width, frame.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var pixels = new int[frame.Width * frame.Height];
            for (var y = 0; y < frame.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * frame.Width, frame.Width);
            for (var i = 0; i < pixels.Length; i++) pixels[i] &= 0xFFFFFF;
            return pixels;
        }
        finally
        {
            frame.UnlockBits(data);
        }
    }

    // MARK: Palette (median cut on a 5-bit-per-channel histogram)

    private sealed class Box
    {
        public required List<int> Bins;
        public long Count;
        public int Range;
        public int Channel;
    }

    internal static (int[] Palette, byte[] Indices) Quantize(int[] pixels)
    {
        var histogram = new int[32768];
        foreach (var p in pixels) histogram[Bin(p)]++;
        var used = new List<int>();
        for (var bin = 0; bin < histogram.Length; bin++) if (histogram[bin] > 0) used.Add(bin);

        var boxes = new List<Box> { Measure(used, histogram) };
        while (boxes.Count < 256)
        {
            var split = boxes.Where(b => b.Bins.Count > 1).OrderByDescending(b => (long)b.Range * b.Count).FirstOrDefault();
            if (split == null) break;
            boxes.Remove(split);
            var shift = split.Channel * 5;
            split.Bins.Sort((a, b) => ((a >> shift) & 31).CompareTo((b >> shift) & 31));
            long half = split.Count / 2, running = 0;
            var cut = 1;
            for (var i = 0; i < split.Bins.Count - 1; i++)
            {
                running += histogram[split.Bins[i]];
                cut = i + 1;
                if (running >= half) break;
            }
            boxes.Add(Measure(split.Bins.GetRange(0, cut), histogram));
            boxes.Add(Measure(split.Bins.GetRange(cut, split.Bins.Count - cut), histogram));
        }

        var palette = new int[boxes.Count];
        var lookup = new byte[32768];
        for (var i = 0; i < boxes.Count; i++)
        {
            long r = 0, g = 0, b = 0, n = 0;
            foreach (var bin in boxes[i].Bins)
            {
                var count = histogram[bin];
                r += ((bin >> 10) & 31) * count;
                g += ((bin >> 5) & 31) * count;
                b += (bin & 31) * count;
                n += count;
            }
            n = Math.Max(1, n);
            int R = (int)(r * 255 / (31 * n)), G = (int)(g * 255 / (31 * n)), B = (int)(b * 255 / (31 * n));
            palette[i] = (R << 16) | (G << 8) | B;
            foreach (var bin in boxes[i].Bins) lookup[bin] = (byte)i;
        }

        var indices = new byte[pixels.Length];
        for (var i = 0; i < pixels.Length; i++) indices[i] = lookup[Bin(pixels[i])];
        return (palette, indices);
    }

    private static int Bin(int rgb) => ((rgb >> 9) & 0x7C00) | ((rgb >> 6) & 0x03E0) | ((rgb >> 3) & 0x001F);

    private static Box Measure(List<int> bins, int[] histogram)
    {
        int[] min = { 31, 31, 31 }, max = { 0, 0, 0 };
        long count = 0;
        foreach (var bin in bins)
        {
            count += histogram[bin];
            for (var c = 0; c < 3; c++)
            {
                var v = (bin >> (c * 5)) & 31;
                if (v < min[c]) min[c] = v;
                if (v > max[c]) max[c] = v;
            }
        }
        var channel = 0;
        for (var c = 1; c < 3; c++) if (max[c] - min[c] > max[channel] - min[channel]) channel = c;
        return new Box { Bins = bins, Count = count, Range = max[channel] - min[channel], Channel = channel };
    }

    // MARK: LZW

    private static class Lzw
    {
        private const int MinCodeSize = 8;

        public static void Encode(byte[] indices, Stream output)
        {
            output.WriteByte(MinCodeSize);
            var packer = new BitPacker(output);
            const int clear = 1 << MinCodeSize, end = clear + 1;
            var codeSize = MinCodeSize + 1;
            var next = end + 1;
            var table = new Dictionary<int, int>(4096);
            packer.Write(clear, codeSize);
            if (indices.Length == 0)
            {
                packer.Write(end, codeSize);
                packer.Flush();
                return;
            }
            var prefix = (int)indices[0];
            for (var i = 1; i < indices.Length; i++)
            {
                var k = indices[i];
                var key = (prefix << 8) | k;
                if (table.TryGetValue(key, out var code))
                {
                    prefix = code;
                    continue;
                }
                packer.Write(prefix, codeSize);
                if (next < 4096)
                {
                    table[key] = next++;
                    if (next > (1 << codeSize) && codeSize < 12) codeSize++;
                }
                else
                {
                    packer.Write(clear, codeSize);
                    table.Clear();
                    codeSize = MinCodeSize + 1;
                    next = end + 1;
                }
                prefix = k;
            }
            packer.Write(prefix, codeSize);
            // The decoder adds one more entry after reading the last code, and may widen before the end code.
            if (next == 1 << codeSize && codeSize < 12) codeSize++;
            packer.Write(end, codeSize);
            packer.Flush();
        }
    }

    /// Packs variable-width codes LSB first into 255-byte data sub-blocks.
    private sealed class BitPacker
    {
        private readonly Stream output;
        private readonly byte[] block = new byte[255];
        private int blockLength;
        private int bits;
        private int bitCount;

        public BitPacker(Stream output) => this.output = output;

        public void Write(int code, int size)
        {
            bits |= code << bitCount;
            bitCount += size;
            while (bitCount >= 8)
            {
                Push((byte)bits);
                bits >>= 8;
                bitCount -= 8;
            }
        }

        private void Push(byte value)
        {
            block[blockLength++] = value;
            if (blockLength == 255) FlushBlock();
        }

        private void FlushBlock()
        {
            if (blockLength == 0) return;
            output.WriteByte((byte)blockLength);
            output.Write(block, 0, blockLength);
            blockLength = 0;
        }

        public void Flush()
        {
            if (bitCount > 0) Push((byte)bits);
            bits = 0;
            bitCount = 0;
            FlushBlock();
            output.WriteByte(0); // block terminator
        }
    }
}
