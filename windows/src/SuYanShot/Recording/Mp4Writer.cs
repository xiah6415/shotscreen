using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;

namespace SuYanShot.Recording;

/// Encodes raw BGRA frames and 48 kHz stereo PCM into an H.264 / AAC MP4 with the system's Media Foundation encoders
/// (hardware when available), fed through a MediaStreamSource. The counterpart of AVAssetWriter on macOS.
internal sealed class Mp4Writer
{
    /// H.264 encoders top out around 4096×2304; larger sources are scaled down to fit.
    public static readonly Size MaxSize = new(4096, 2304);

    private sealed record Sample(byte[] Data, int Length, TimeSpan Time, TimeSpan Duration, bool Pooled);

    private readonly BlockingCollection<Sample> video;
    private readonly BlockingCollection<Sample> audio = new(new ConcurrentQueue<Sample>());
    private readonly TimeSpan frameDuration;
    private readonly IRandomAccessStream output;
    private Task? transcode;

    public Size FrameSize { get; }
    public bool HasAudio { get; }

    /// Video frames dropped because the encoder fell behind.
    public int DroppedFrames { get; private set; }

    private Mp4Writer(Size frameSize, int frameRate, bool hasAudio, IRandomAccessStream output)
    {
        FrameSize = frameSize;
        HasAudio = hasAudio;
        this.output = output;
        frameDuration = TimeSpan.FromSeconds(1.0 / frameRate);
        video = new BlockingCollection<Sample>(new ConcurrentQueue<Sample>(), Math.Max(8, frameRate));
    }

    /// Even dimensions (encoders need them), scaled down to <see cref="MaxSize"/> keeping the aspect ratio.
    public static Size OutputSize(Size source)
    {
        double w = Math.Max(2, source.Width), h = Math.Max(2, source.Height);
        var scale = Math.Min(1, Math.Min(MaxSize.Width / w, MaxSize.Height / h));
        return new Size(Math.Max(2, (int)(w * scale) / 2 * 2), Math.Max(2, (int)(h * scale) / 2 * 2));
    }

    /// Starts encoding to <paramref name="path"/>. Frames must be exactly <paramref name="frameSize"/> (even width and height).
    public static async Task<Mp4Writer> Start(string path, Size frameSize, int frameRate, bool hasAudio)
    {
        if (frameSize.Width % 2 != 0 || frameSize.Height % 2 != 0) throw new ArgumentException("Frame size must be even", nameof(frameSize));
        var stream = await FileRandomAccessStream.OpenAsync(Path.GetFullPath(path), FileAccessMode.ReadWrite, StorageOpenOptions.None, FileOpenDisposition.CreateAlways);
        var writer = new Mp4Writer(frameSize, frameRate, hasAudio, stream);
        try
        {
            await writer.Begin(frameRate);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
        return writer;
    }

    private async Task Begin(int frameRate)
    {
        var videoInput = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)FrameSize.Width, (uint)FrameSize.Height);
        videoInput.FrameRate.Numerator = (uint)frameRate;
        videoInput.FrameRate.Denominator = 1;
        var videoDescriptor = new VideoStreamDescriptor(videoInput);
        AudioStreamDescriptor? audioDescriptor = HasAudio
            ? new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(AudioMixer.SampleRate, AudioMixer.Channels, 16))
            : null;
        var source = audioDescriptor != null ? new MediaStreamSource(videoDescriptor, audioDescriptor) : new MediaStreamSource(videoDescriptor);
        source.BufferTime = TimeSpan.Zero;
        source.CanSeek = false;
        source.SampleRequested += (_, args) =>
        {
            var request = args.Request;
            var queue = request.StreamDescriptor is VideoStreamDescriptor ? video : audio;
            var deferral = request.GetDeferral();
            Task.Run(() =>
            {
                try
                {
                    if (queue.TryTake(out var sample, Timeout.Infinite))
                    {
                        var mediaSample = MediaStreamSample.CreateFromBuffer(sample.Data.AsBuffer(0, sample.Length), sample.Time);
                        mediaSample.Duration = sample.Duration;
                        mediaSample.KeyFrame = true;
                        if (sample.Pooled) mediaSample.Processed += (_, _) => ArrayPool<byte>.Shared.Return(sample.Data);
                        request.Sample = mediaSample;
                    }
                    // An empty, completed queue leaves Sample null: end of that stream.
                }
                catch (InvalidOperationException)
                {
                }
                finally
                {
                    deferral.Complete();
                }
            });
        };

        // A hand-built profile has no container media type; start from the MP4 preset and adjust it.
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        profile.Audio = HasAudio ? AudioEncodingProperties.CreateAac(AudioMixer.SampleRate, AudioMixer.Channels, 128_000) : null;
        profile.Video.Width = (uint)FrameSize.Width;
        profile.Video.Height = (uint)FrameSize.Height;
        profile.Video.FrameRate.Numerator = (uint)frameRate;
        profile.Video.FrameRate.Denominator = 1;
        profile.Video.PixelAspectRatio.Numerator = 1;
        profile.Video.PixelAspectRatio.Denominator = 1;
        // The same rule as the macOS recorder: about a tenth of a bit per pixel per frame, between 2 and 60 Mbit/s.
        profile.Video.Bitrate = (uint)Math.Clamp((long)FrameSize.Width * FrameSize.Height * frameRate / 10, 2_000_000, 60_000_000);

        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
        PrepareTranscodeResult prepared;
        try
        {
            prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, output, profile);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"無法建立影片編碼器（0x{ex.HResult:X8}）", ex);
        }
        if (!prepared.CanTranscode) throw new InvalidOperationException($"無法建立影片編碼器（{prepared.FailureReason}）");
        transcode = prepared.TranscodeAsync().AsTask();
    }

    /// Queues a frame of BGRA pixels, bottom row first (Media Foundation's RGB layout, the same as a bottom-up DIB). The array should come from ArrayPool&lt;byte&gt;.Shared; it is returned
    /// there once encoded, or at once if the frame is dropped. Returns false when the encoder is behind and the frame was dropped.
    public bool AddFrame(byte[] pooledPixels, TimeSpan time)
    {
        var length = FrameSize.Width * FrameSize.Height * 4;
        if (!video.IsAddingCompleted && video.TryAdd(new Sample(pooledPixels, length, time, frameDuration, true))) return true;
        ArrayPool<byte>.Shared.Return(pooledPixels);
        DroppedFrames++;
        return false;
    }

    /// Queues 16-bit stereo PCM that continues the audio track (its first sample is at <paramref name="time"/>).
    public void AddAudio(byte[] pcm, TimeSpan time)
    {
        if (!HasAudio || pcm.Length == 0 || audio.IsAddingCompleted) return;
        var duration = TimeSpan.FromSeconds(pcm.Length / (double)AudioMixer.BytesPerFrame / AudioMixer.SampleRate);
        audio.Add(new Sample(pcm, pcm.Length, time, duration, false));
    }

    /// Ends both streams and waits until the file is written.
    public async Task Finish()
    {
        video.CompleteAdding();
        audio.CompleteAdding();
        try
        {
            if (transcode != null) await transcode;
        }
        finally
        {
            output.Dispose();
        }
    }

    /// Stops without a usable file (the caller deletes it).
    public async Task Abort()
    {
        video.CompleteAdding();
        audio.CompleteAdding();
        try
        {
            if (transcode != null) await transcode;
        }
        catch
        {
        }
        finally
        {
            output.Dispose();
        }
    }
}
