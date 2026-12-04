namespace SuYanShot.Recording;

/// Mixes every sound source (system sound, microphone) into one 48 kHz 16-bit stereo track, placing each packet on the
/// recording timeline by its timestamp. Gaps (nothing playing, pauses) stay silent, packets that arrive too late are
/// dropped, and two sources playing at once are added together.
internal sealed class AudioMixer
{
    public const int SampleRate = 48_000;
    public const int Channels = 2;
    public const int BytesPerFrame = Channels * sizeof(short);

    private readonly object gate = new();
    private readonly int[] ring;
    private readonly int capacityFrames;
    /// The first frame not yet handed to the writer.
    private long readFrame;

    public AudioMixer(TimeSpan? capacity = null)
    {
        capacityFrames = (int)(SampleRate * (capacity ?? TimeSpan.FromSeconds(10)).TotalSeconds);
        ring = new int[capacityFrames * Channels];
    }

    public static long FrameAt(TimeSpan time) => (long)Math.Round(time.TotalSeconds * SampleRate);

    /// Adds interleaved stereo samples starting at a timeline frame.
    public void Add(long startFrame, ReadOnlySpan<short> samples)
    {
        var frames = samples.Length / Channels;
        lock (gate)
        {
            for (var i = 0; i < frames; i++)
            {
                var frame = startFrame + i;
                if (frame < readFrame || frame >= readFrame + capacityFrames) continue;
                var slot = (int)(frame % capacityFrames) * Channels;
                ring[slot] += samples[i * Channels];
                ring[slot + 1] += samples[i * Channels + 1];
            }
        }
    }

    /// Takes everything up to (not including) a timeline frame as 16-bit PCM bytes, clipping loud mixes.
    public byte[] Take(long endFrame)
    {
        lock (gate)
        {
            var frames = (int)Math.Clamp(endFrame - readFrame, 0, capacityFrames);
            var bytes = new byte[frames * BytesPerFrame];
            var output = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
            for (var i = 0; i < frames; i++)
            {
                var slot = (int)((readFrame + i) % capacityFrames) * Channels;
                output[i * 2] = (short)Math.Clamp(ring[slot], short.MinValue, short.MaxValue);
                output[i * 2 + 1] = (short)Math.Clamp(ring[slot + 1], short.MinValue, short.MaxValue);
                ring[slot] = 0;
                ring[slot + 1] = 0;
            }
            readFrame += frames;
            return bytes;
        }
    }

    public long ReadFrame
    {
        get { lock (gate) return readFrame; }
    }
}
