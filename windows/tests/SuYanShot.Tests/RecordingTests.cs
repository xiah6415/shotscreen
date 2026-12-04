using System.Buffers;
using SuYanShot.Recording;
using Xunit;

namespace SuYanShot.Tests;

public sealed class RecordingTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "SuYanShotTests", Guid.NewGuid().ToString("N"));

    public RecordingTests() => Directory.CreateDirectory(folder);

    public void Dispose()
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); } catch (IOException) { }
    }

    /// Top half red, bottom half blue, with a white bar that moves right as time passes. Rows bottom-up, like a DIB.
    private static byte[] Frame(Size size, int index, int count)
    {
        var pixels = ArrayPool<byte>.Shared.Rent(size.Width * size.Height * 4);
        var bar = size.Width * index / Math.Max(1, count);
        for (var row = 0; row < size.Height; row++)
            for (var x = 0; x < size.Width; x++)
            {
                var i = (row * size.Width + x) * 4;
                var white = Math.Abs(x - bar) < 8;
                var top = row >= size.Height / 2;
                pixels[i] = (byte)(white ? 255 : top ? 0 : 255);       // B
                pixels[i + 1] = (byte)(white ? 255 : 0);                 // G
                pixels[i + 2] = (byte)(white ? 255 : top ? 255 : 0);    // R
                pixels[i + 3] = 255;
            }
        return pixels;
    }

    private static byte[] Tone(int frames, long startFrame)
    {
        var bytes = new byte[frames * AudioMixer.BytesPerFrame];
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
        for (var i = 0; i < frames; i++)
        {
            var value = (short)(Math.Sin(2 * Math.PI * 440 * (startFrame + i) / AudioMixer.SampleRate) * 8000);
            samples[i * 2] = value;
            samples[i * 2 + 1] = value;
        }
        return bytes;
    }

    private async Task<string> WriteSample(bool audio, int seconds = 2, int fps = 30)
    {
        var size = new Size(320, 240);
        var path = Path.Combine(folder, "sample.mp4");
        var writer = await Mp4Writer.Start(path, size, fps, audio);
        var count = seconds * fps;
        long audioFrame = 0;
        for (var i = 0; i < count; i++)
        {
            var time = TimeSpan.FromSeconds(i / (double)fps);
            Assert.True(SpinWait.SpinUntil(() => writer.AddFrame(Frame(size, i, count), time) || true, 1000));
            if (audio)
            {
                var until = AudioMixer.FrameAt(TimeSpan.FromSeconds((i + 1) / (double)fps));
                writer.AddAudio(Tone((int)(until - audioFrame), audioFrame), TimeSpan.FromSeconds(audioFrame / (double)AudioMixer.SampleRate));
                audioFrame = until;
            }
            await Task.Delay(5);
        }
        await writer.Finish();
        return path;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WritesAnUprightMp4ThatCanBeReadBack(bool audio)
    {
        var path = await WriteSample(audio);
        Assert.True(new FileInfo(path).Length > 1000);
        var duration = await VideoFile.Duration(path);
        Assert.InRange(duration.TotalSeconds, 1.8, 2.3);
        Assert.Equal(new Size(320, 240), await VideoFile.FrameSize(path));

        using var frame = await VideoFile.Frame(path, TimeSpan.FromSeconds(0.5), 320);
        var top = frame.GetPixel(frame.Width - 20, frame.Height / 4);
        var bottom = frame.GetPixel(frame.Width - 20, frame.Height * 3 / 4);
        Assert.True(top.R > 180 && top.B < 80, $"top should be red, was {top}");
        Assert.True(bottom.B > 180 && bottom.R < 80, $"bottom should be blue, was {bottom}");
    }

    [Fact]
    public async Task ExportsALoopingGif()
    {
        var path = await WriteSample(audio: false);
        var gif = await GifExporter.Export(path, frameRate: 10, maxWidth: 160);
        Assert.Equal(Path.ChangeExtension(path, ".gif"), gif);
        using var image = Image.FromFile(gif);
        Assert.Equal(160, image.Width);
        var frames = image.GetFrameCount(System.Drawing.Imaging.FrameDimension.Time);
        Assert.InRange(frames, 15, 21);
    }

    [Fact]
    public void MixerPlacesPacketsOnTheTimelineAndAddsSources()
    {
        var mixer = new AudioMixer(TimeSpan.FromSeconds(1));
        mixer.Add(10, new short[] { 100, 100, 200, 200 });
        mixer.Add(11, new short[] { 30000, 30000 });
        var pcm = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(mixer.Take(13).AsSpan()).ToArray();
        Assert.Equal(26, pcm.Length);
        Assert.Equal(0, pcm[18]);
        Assert.Equal(100, pcm[20]);
        Assert.Equal(30200, pcm[22]);
        mixer.Add(12, new short[] { 5, 5 }); // too late: already taken
        mixer.Add(13, new short[] { 30000, 30000 });
        mixer.Add(13, new short[] { 30000, 30000 });
        var next = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(mixer.Take(14).AsSpan()).ToArray();
        Assert.Equal(new short[] { short.MaxValue, short.MaxValue }, next);
    }

    [Fact]
    public void ClockRemovesPauses()
    {
        var clock = new RecordingClock(start: 1_000);
        Assert.Null(clock.Map(500));
        Assert.Equal(TimeSpan.FromTicks(400), clock.Map(1_400));
        clock.Pause(at: 2_000);
        Assert.Null(clock.Map(2_500));
        clock.Resume(at: 3_000);
        Assert.Null(clock.Map(2_999));
        Assert.Equal(TimeSpan.FromTicks(1_500), clock.Map(3_500));
        Assert.Equal(TimeSpan.FromTicks(500), clock.Map(1_500));
    }
}
