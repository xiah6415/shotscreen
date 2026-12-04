using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;
using Windows.Storage.Streams;

namespace SuYanShot.Recording;

/// Reads a finished recording back: its length and frames (for the preview card's poster and for GIFs).
internal static class VideoFile
{
    public static async Task<MediaComposition> Open(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
        var clip = await MediaClip.CreateFromFileAsync(file);
        var composition = new MediaComposition();
        composition.Clips.Add(clip);
        return composition;
    }

    public static async Task<TimeSpan> Duration(string path) => (await Open(path)).Duration;

    /// The frame size, from the file's video stream.
    public static async Task<Size> FrameSize(string path)
    {
        var composition = await Open(path);
        var properties = composition.Clips[0].GetVideoEncodingProperties();
        return new Size((int)properties.Width, (int)properties.Height);
    }

    /// One frame scaled to fit <paramref name="maxWidth"/> (keeping the aspect ratio).
    public static async Task<Bitmap> Frame(string path, TimeSpan time, int maxWidth)
    {
        var composition = await Open(path);
        var size = Fit(composition, maxWidth);
        using var stream = await composition.GetThumbnailAsync(time, size.Width, size.Height, VideoFramePrecision.NearestFrame);
        return ToBitmap(stream);
    }

    internal static Size Fit(MediaComposition composition, int maxWidth)
    {
        var properties = composition.Clips[0].GetVideoEncodingProperties();
        double w = Math.Max(1, properties.Width), h = Math.Max(1, properties.Height);
        var scale = Math.Min(1, maxWidth / w);
        return new Size(Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
    }

    internal static Bitmap ToBitmap(IRandomAccessStream stream)
    {
        using var managed = stream.AsStreamForRead();
        using var decoded = new Bitmap(managed);
        return new Bitmap(decoded); // detach from the stream
    }
}

/// Converts a recording into a looping GIF next to it (same name, .gif), like the macOS card's 轉成 GIF.
internal static class GifExporter
{
    /// Long clips get a lower frame rate so the GIF stays a reasonable size.
    public const int MaxFrames = 900;

    public static async Task<string> Export(string video, double frameRate = 12, int maxWidth = 800, IProgress<double>? progress = null)
    {
        var composition = await VideoFile.Open(video);
        var duration = composition.Duration.TotalSeconds;
        if (!(duration > 0)) throw new InvalidOperationException("沒有錄到任何畫面。");
        var fps = Math.Min(frameRate, MaxFrames / duration);
        var count = Math.Max(1, (int)Math.Floor(duration * fps));
        var size = VideoFile.Fit(composition, maxWidth);

        var output = Path.ChangeExtension(video, ".gif");
        var temporary = output + ".partial";
        try
        {
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write))
            using (var gif = new GifWriter(new BufferedStream(file, 1 << 16), size.Width, size.Height))
            {
                // GIF delays are in hundredths of a second; carry the rounding so the total length stays right.
                double owed = 0;
                const int batch = 30;
                for (var start = 0; start < count; start += batch)
                {
                    var times = Enumerable.Range(start, Math.Min(batch, count - start)).Select(i => TimeSpan.FromSeconds(i / fps)).ToList();
                    var frames = await composition.GetThumbnailsAsync(times, size.Width, size.Height, VideoFramePrecision.NearestFrame);
                    for (var i = 0; i < frames.Count; i++)
                    {
                        using var stream = frames[i];
                        using var bitmap = VideoFile.ToBitmap(stream);
                        owed += 100 / fps;
                        var delay = (int)Math.Max(2, Math.Round(owed));
                        owed -= delay;
                        // Frames are encoded off the UI thread.
                        await Task.Run(() => gif.AddFrame(bitmap, delay));
                        progress?.Report((start + i + 1) / (double)count);
                    }
                }
            }
            File.Move(temporary, output, overwrite: true);
            return output;
        }
        catch
        {
            try { File.Delete(temporary); } catch (IOException) { }
            throw;
        }
    }
}