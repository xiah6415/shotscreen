using System.Diagnostics;

namespace SuYanShot.Recording;

/// The recording's timeline. Like the macOS recorder, pausing removes the paused stretch, so a moment is mapped to
/// "time since start, minus every pause before it". Times are in 100 ns units on the performance counter, which is what
/// WASAPI stamps audio packets with, so sound and picture line up.
internal sealed class RecordingClock
{
    private readonly object gate = new();
    private readonly List<(long Start, long End)> pauses = new();
    private long? pausedAt;

    private long start = long.MaxValue;

    /// When the recording began; nothing maps before <see cref="Begin"/>.
    public long Start
    {
        get { lock (gate) return start; }
    }

    public RecordingClock(long? start = null)
    {
        if (start is long value) this.start = value;
    }

    public void Begin(long? at = null)
    {
        lock (gate) start = at ?? Now100ns;
    }

    public static long Now100ns
    {
        get
        {
            var ticks = Stopwatch.GetTimestamp();
            return (long)(ticks * (10_000_000.0 / Stopwatch.Frequency));
        }
    }

    public bool IsPaused
    {
        get { lock (gate) return pausedAt != null; }
    }

    public void Pause(long? at = null)
    {
        lock (gate) pausedAt ??= at ?? Now100ns;
    }

    public void Resume(long? at = null)
    {
        lock (gate)
        {
            if (pausedAt is not long began) return;
            pauses.Add((began, Math.Max(began, at ?? Now100ns)));
            pausedAt = null;
        }
    }

    /// Recording time of a moment, or null if it falls before the start or inside a pause.
    public TimeSpan? Map(long time)
    {
        lock (gate)
        {
            if (time < start) return null;
            if (pausedAt is long open && time >= open) return null;
            long removed = 0;
            foreach (var (from, to) in pauses)
            {
                if (time >= to) removed += to - from;
                else if (time >= from) return null;
            }
            return TimeSpan.FromTicks(time - start - removed);
        }
    }

    /// Recording time now; while paused, the time the pause began.
    public TimeSpan Elapsed
    {
        get
        {
            lock (gate)
            {
                var at = pausedAt ?? Now100ns;
                long removed = 0;
                foreach (var (from, to) in pauses) removed += to - from;
                if (start == long.MaxValue) return TimeSpan.Zero;
                return TimeSpan.FromTicks(Math.Max(0, at - start - removed));
            }
        }
    }
}
