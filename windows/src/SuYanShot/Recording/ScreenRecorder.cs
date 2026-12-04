using System.Diagnostics;
using System.Runtime.InteropServices;
using SuYanShot.Native;

namespace SuYanShot.Recording;

/// What to record: a fixed region, a window (followed as it moves), or a whole monitor. Rectangles are screen pixels.
internal abstract record RecordingTarget
{
    public sealed record Region(Rectangle ScreenRect) : RecordingTarget;
    public sealed record Window(IntPtr Handle) : RecordingTarget;
    public sealed record Screen(Rectangle Monitor) : RecordingTarget;

    /// The rectangle to capture right now, <paramref name="size"/> big (a window keeps its starting size as it moves).
    public Rectangle CurrentRect(Size size) => this switch
    {
        Region region => new Rectangle(region.ScreenRect.Location, size),
        Screen screen => new Rectangle(screen.Monitor.Location, size),
        Window window when NativeMethods.VisibleBounds(window.Handle) is { Width: > 0 } bounds && !NativeMethods.IsIconic(window.Handle)
            => new Rectangle(bounds.Location, size),
        _ => Rectangle.Empty,
    };

    public Size InitialSize => this switch
    {
        Region region => region.ScreenRect.Size,
        Screen screen => screen.Monitor.Size,
        Window window => NativeMethods.VisibleBounds(window.Handle).Size,
        _ => Size.Empty,
    };
}

internal sealed record RecordingOptions(int FrameRate, bool ShowsCursor, bool SystemAudio, bool Microphone, int? AudioProcessId);

/// Records the screen to an MP4: frames are grabbed on a timer, sound comes from WASAPI, both are placed on one timeline
/// (<see cref="RecordingClock"/>) and encoded by <see cref="Mp4Writer"/>. Pausing removes the paused stretch, as on macOS.
internal sealed class ScreenRecorder
{
    /// Sound is handed to the encoder this long after it was captured, so late packets still find their place.
    private static readonly TimeSpan AudioLatency = TimeSpan.FromMilliseconds(300);

    private readonly RecordingTarget target;
    private readonly RecordingOptions options;
    private readonly string path;
    private readonly RecordingClock clock = new();
    private readonly AudioMixer mixer = new();
    private readonly List<AudioCapture> audio = new();
    private readonly CancellationTokenSource stop = new();
    private Mp4Writer? writer;
    private FrameGrabber? grabber;
    private Size captureSize;
    private Thread? videoThread;
    private Thread? audioThread;
    private int framesWritten;

    /// Raised on a worker thread if recording breaks down (the file is unusable until Stop reports it).
    public event Action<Exception>? Failed;

    public string Path => path;
    public TimeSpan Elapsed => clock.Elapsed;
    public bool IsPaused => clock.IsPaused;
    public Size OutputSize => writer?.FrameSize ?? Size.Empty;

    private ScreenRecorder(RecordingTarget target, RecordingOptions options, string path)
    {
        this.target = target;
        this.options = options;
        this.path = path;
    }

    /// Opens the sound sources and the encoder, then starts recording. Throws (with nothing left behind) if any part
    /// cannot start, e.g. <see cref="AudioUnavailableException"/> for a blocked microphone.
    public static async Task<ScreenRecorder> Start(RecordingTarget target, RecordingOptions options, string path)
    {
        var recorder = new ScreenRecorder(target, options, path);
        try
        {
            await recorder.Open();
        }
        catch
        {
            await recorder.Close(deleteFile: true);
            throw;
        }
        recorder.Run();
        return recorder;
    }

    private async Task Open()
    {
        // Even dimensions, so the encoder takes frames at their real size without scaling.
        var initial = target.InitialSize;
        captureSize = new Size(initial.Width / 2 * 2, initial.Height / 2 * 2);
        if (captureSize.Width < 16 || captureSize.Height < 16) throw new InvalidOperationException("要錄的範圍太小。");
        if (options.SystemAudio)
            audio.Add(await AudioCapture.SystemSound(mixer, clock, options.AudioProcessId, Environment.ProcessId));
        if (options.Microphone)
            audio.Add(AudioCapture.Microphone(mixer, clock));
        var outputSize = Mp4Writer.OutputSize(captureSize);
        writer = await Mp4Writer.Start(path, outputSize, options.FrameRate, hasAudio: audio.Count > 0);
        grabber = new FrameGrabber(outputSize) { ShowsCursor = options.ShowsCursor };
    }

    private void Run()
    {
        timeBeginPeriod(1); // 1 ms sleeps, for an even frame rate
        clock.Begin();
        foreach (var source in audio) source.Start();
        videoThread = new Thread(CaptureFrames) { IsBackground = true, Name = "拾光 錄影畫面", Priority = ThreadPriority.AboveNormal };
        videoThread.Start();
        if (writer!.HasAudio)
        {
            audioThread = new Thread(PumpAudio) { IsBackground = true, Name = "拾光 錄影聲音" };
            audioThread.Start();
        }
    }

    private void CaptureFrames()
    {
        var interval = TimeSpan.FromSeconds(1.0 / options.FrameRate);
        var watch = Stopwatch.StartNew();
        var next = TimeSpan.Zero;
        var rect = target.CurrentRect(captureSize);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var wait = next - watch.Elapsed;
                if (wait > TimeSpan.Zero) Thread.Sleep(wait);
                next += interval;
                // Fell behind (slow capture): skip ahead instead of bursting frames.
                if (next < watch.Elapsed) next = watch.Elapsed + interval;
                if (stop.IsCancellationRequested) break;
                if (clock.Map(RecordingClock.Now100ns) is not TimeSpan time) continue; // paused
                var current = target.CurrentRect(captureSize);
                if (!current.IsEmpty) rect = current; // a closed or minimized window keeps its last place
                var pixels = grabber!.Grab(rect);
                if (writer!.AddFrame(pixels, time)) Interlocked.Increment(ref framesWritten);
            }
        }
        catch (Exception ex)
        {
            Failed?.Invoke(ex);
        }
    }

    private void PumpAudio()
    {
        try
        {
            while (!stop.Token.WaitHandle.WaitOne(20)) Flush(clock.Elapsed - AudioLatency);
        }
        catch (Exception ex)
        {
            Failed?.Invoke(ex);
        }
    }

    /// Hands mixed sound up to <paramref name="until"/> to the encoder.
    private void Flush(TimeSpan until)
    {
        var from = mixer.ReadFrame;
        var end = AudioMixer.FrameAt(until);
        if (end <= from) return;
        writer!.AddAudio(mixer.Take(end), TimeSpan.FromSeconds(from / (double)AudioMixer.SampleRate));
    }

    public void Pause() => clock.Pause();

    public void Resume() => clock.Resume();

    /// Finishes the file and returns its path. The video runs until now (or until the pause began).
    public async Task<string> Stop()
    {
        var end = clock.Elapsed;
        await StopThreads();
        if (writer!.HasAudio) Flush(end);
        if (framesWritten == 0)
        {
            await Close(deleteFile: true);
            throw new InvalidOperationException("沒有錄到任何畫面。");
        }
        try
        {
            await writer.Finish();
        }
        catch (Exception ex)
        {
            await Close(deleteFile: true);
            throw new InvalidOperationException($"影片存檔失敗：{ex.Message}", ex);
        }
        await Close(deleteFile: false);
        return path;
    }

    /// Stops and deletes the partial file.
    public async Task Cancel()
    {
        await StopThreads();
        if (writer != null) await writer.Abort();
        await Close(deleteFile: true);
    }

    private async Task StopThreads()
    {
        stop.Cancel();
        await Task.Run(() =>
        {
            videoThread?.Join(3000);
            audioThread?.Join(3000);
            foreach (var source in audio) source.Stop();
        });
    }

    private bool closed;

    private async Task Close(bool deleteFile)
    {
        if (closed) return;
        closed = true;
        stop.Cancel();
        foreach (var source in audio)
        {
            try { source.Dispose(); } catch (COMException) { }
        }
        audio.Clear();
        grabber?.Dispose();
        grabber = null;
        if (videoThread != null) timeEndPeriod(1);
        if (deleteFile)
        {
            if (writer != null) await writer.Abort();
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
        }
    }

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
}
