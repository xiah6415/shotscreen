using System.Runtime.InteropServices;

namespace SuYanShot.Recording;

/// Captures sound with WASAPI as 48 kHz 16-bit stereo and places it on the recording timeline through
/// <see cref="AudioMixer"/>. System sound uses process loopback (Windows 10 2004+), which can either record one app
/// (and its child processes, e.g. a browser's audio process) or everything except a process — 拾光 itself, as
/// macOS excludes its own sound. The microphone is the default recording device, converted by Windows to the same format.
internal sealed class AudioCapture : IDisposable
{
    public enum Kind { SystemSound, Microphone }

    private readonly IAudioClient client;
    private readonly IAudioCaptureClient capture;
    private readonly AutoResetEvent ready = new(false);
    private readonly AudioMixer mixer;
    private readonly RecordingClock clock;
    private readonly Thread thread;
    private volatile bool stopping;

    /// Set when capturing failed after starting (e.g. the device was unplugged); the recording keeps going without it.
    public Exception? Failure { get; private set; }

    public Kind Source { get; }

    private AudioCapture(Kind kind, IAudioClient client, AudioMixer mixer, RecordingClock clock)
    {
        Source = kind;
        this.client = client;
        this.mixer = mixer;
        this.clock = clock;
        var format = WaveFormat();
        var flags = AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
        if (kind == Kind.SystemSound) flags |= AUDCLNT_STREAMFLAGS_LOOPBACK;
        var formatPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEFORMATEX>());
        try
        {
            Marshal.StructureToPtr(format, formatPointer, false);
            Check(client.Initialize(0 /* shared */, flags, 2_000_000 /* 200 ms buffer */, 0, formatPointer, IntPtr.Zero), "初始化");
        }
        finally
        {
            Marshal.FreeHGlobal(formatPointer);
        }
        Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()), "設定事件");
        var iid = typeof(IAudioCaptureClient).GUID;
        Check(client.GetService(ref iid, out var service), "取得擷取介面");
        capture = (IAudioCaptureClient)service;
        thread = new Thread(Run) { IsBackground = true, Name = $"拾光 {kind}", Priority = ThreadPriority.AboveNormal };
    }

    /// Sound the computer plays: only <paramref name="includeProcessId"/> and its children when given, otherwise
    /// everything except <paramref name="excludeProcessId"/> (拾光) and its children.
    public static async Task<AudioCapture> SystemSound(AudioMixer mixer, RecordingClock clock, int? includeProcessId, int excludeProcessId)
    {
        var client = await ActivateProcessLoopback(includeProcessId ?? excludeProcessId, include: includeProcessId != null);
        return new AudioCapture(Kind.SystemSound, client, mixer, clock);
    }

    public static AudioCapture Microphone(AudioMixer mixer, RecordingClock clock)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        try
        {
            var hr = enumerator.GetDefaultAudioEndpoint(1 /* eCapture */, 0 /* eConsole */, out var device);
            if (hr == unchecked((int)0x80070490) /* E_NOTFOUND */) throw new AudioUnavailableException("找不到麥克風。請確認已接上麥克風，並在 Windows 音效設定中啟用。");
            Check(hr, "找麥克風");
            var iid = typeof(IAudioClient).GUID;
            hr = device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var activated);
            if (hr == unchecked((int)0x80070005)) throw MicrophoneBlocked();
            Check(hr, "開啟麥克風");
            try
            {
                return new AudioCapture(Kind.Microphone, (IAudioClient)activated, mixer, clock);
            }
            catch (COMException ex) when (ex.HResult == unchecked((int)0x80070005))
            {
                throw MicrophoneBlocked();
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private static AudioUnavailableException MicrophoneBlocked() =>
        new("Windows 不允許拾光使用麥克風。請到「設定 → 隱私權與安全性 → 麥克風」打開「讓桌面應用程式存取您的麥克風」，或在錄影工具列把麥克風關掉。");

    public void Start()
    {
        Check(client.Start(), "開始錄音");
        thread.Start();
    }

    public void Stop()
    {
        stopping = true;
        ready.Set();
        if (thread.IsAlive) thread.Join(2000);
        try { client.Stop(); } catch (COMException) { }
    }

    public void Dispose()
    {
        Stop();
        Marshal.ReleaseComObject(capture);
        Marshal.ReleaseComObject(client);
        ready.Dispose();
    }

    private void Run()
    {
        try
        {
            while (!stopping)
            {
                ready.WaitOne(200);
                if (stopping) break;
                Drain();
            }
        }
        catch (Exception ex)
        {
            Failure = ex;
        }
    }

    private unsafe void Drain()
    {
        while (true)
        {
            Check(capture.GetNextPacketSize(out var packet), "讀取聲音");
            if (packet == 0) return;
            Check(capture.GetBuffer(out var data, out var frames, out var flags, out _, out var qpc), "讀取聲音");
            try
            {
                // The packet's first sample was captured at qpc (100 ns units); fall back to "now minus its length".
                var start = qpc != 0 ? (long)qpc : RecordingClock.Now100ns - frames * 10_000_000L / AudioMixer.SampleRate;
                if (clock.Map(start) is TimeSpan at && (flags & AUDCLNT_BUFFERFLAGS_SILENT) == 0 && frames > 0)
                    mixer.Add(AudioMixer.FrameAt(at), new ReadOnlySpan<short>((void*)data, (int)frames * AudioMixer.Channels));
            }
            finally
            {
                capture.ReleaseBuffer(frames);
            }
        }
    }

    private static WAVEFORMATEX WaveFormat() => new()
    {
        wFormatTag = 1, // WAVE_FORMAT_PCM
        nChannels = AudioMixer.Channels,
        nSamplesPerSec = AudioMixer.SampleRate,
        wBitsPerSample = 16,
        nBlockAlign = AudioMixer.BytesPerFrame,
        nAvgBytesPerSec = AudioMixer.SampleRate * AudioMixer.BytesPerFrame,
        cbSize = 0,
    };

    private static void Check(int hr, string step)
    {
        if (hr < 0) throw new COMException($"聲音{step}失敗（0x{hr:X8}）", hr);
    }

    // MARK: Process loopback activation

    private static async Task<IAudioClient> ActivateProcessLoopback(int processId, bool include)
    {
        var parameters = new AUDIOCLIENT_ACTIVATION_PARAMS
        {
            ActivationType = 1, // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
            TargetProcessId = (uint)processId,
            ProcessLoopbackMode = include ? 0 : 1, // INCLUDE / EXCLUDE_TARGET_PROCESS_TREE
        };
        var size = Marshal.SizeOf<AUDIOCLIENT_ACTIVATION_PARAMS>();
        var blob = Marshal.AllocHGlobal(size);
        var variant = Marshal.AllocHGlobal(24);
        try
        {
            Marshal.StructureToPtr(parameters, blob, false);
            // PROPVARIANT { VT_BLOB, BLOB { cbSize, pBlobData } }
            for (var i = 0; i < 24; i++) Marshal.WriteByte(variant, i, 0);
            Marshal.WriteInt16(variant, 0, 65 /* VT_BLOB */);
            Marshal.WriteInt32(variant, 8, size);
            Marshal.WriteIntPtr(variant, 16, blob);

            var handler = new ActivationHandler();
            var iid = typeof(IAudioClient).GUID;
            var hr = ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, variant, handler, out var operation);
            Check(hr, "啟動");
            var client = await handler.Result.WaitAsync(TimeSpan.FromSeconds(5));
            GC.KeepAlive(operation);
            return client;
        }
        finally
        {
            Marshal.FreeHGlobal(variant);
            Marshal.FreeHGlobal(blob);
        }
    }

    /// Completion callback for ActivateAudioInterfaceAsync; must be agile (it is called on a worker thread).
    [ComVisible(true)]
    private sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        private readonly TaskCompletionSource<IAudioClient> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IAudioClient> Result => completion.Task;

        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
        {
            try
            {
                var hr = operation.GetActivateResult(out var result, out var activated);
                if (hr < 0 || result < 0) completion.TrySetException(new COMException($"無法錄系統聲音（0x{(result < 0 ? result : hr):X8}）", result < 0 ? result : hr));
                else completion.TrySetResult((IAudioClient)activated);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
            return 0;
        }
    }

    // MARK: Interop

    private const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    private const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;
    private const uint AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000;
    private const uint AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = 0x80000000;
    private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public int nSamplesPerSec;
        public int nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AUDIOCLIENT_ACTIVATION_PARAMS
    {
        public int ActivationType;
        public uint TargetProcessId;
        public int ProcessLoopbackMode;
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath, ref Guid riid,
        IntPtr activationParams, IActivateAudioInterfaceCompletionHandler completionHandler, out IActivateAudioInterfaceAsyncOperation operation);

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig] int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAgileObject
    {
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object activated);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }
}

/// A sound source that cannot be used; the message is shown to the user as is.
internal sealed class AudioUnavailableException : Exception
{
    public AudioUnavailableException(string message) : base(message)
    {
    }
}
