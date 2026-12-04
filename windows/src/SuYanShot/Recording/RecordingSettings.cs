using System.Diagnostics;
using SuYanShot.App;
using SuYanShot.Native;

namespace SuYanShot.Recording;

/// Screen recording preferences (stored in settings.json), shared by Settings and the bar shown before recording,
/// matching the macOS RecordingSettings.
internal sealed class RecordingSettings
{
    public static readonly int[] FrameRates = { 30, 60 };

    private readonly AppSettings settings;

    /// Raised after any change, so the start bar and Settings stay in step.
    public event Action? Changed;

    public RecordingSettings(AppSettings settings) => this.settings = settings;

    public int FrameRate { get => settings.RecordingFrameRate; set => Set(() => settings.RecordingFrameRate = value); }
    public bool ShowsCursor { get => settings.RecordingShowsCursor; set => Set(() => settings.RecordingShowsCursor = value); }
    public bool SystemAudio { get => settings.RecordingSystemAudio; set => Set(() => settings.RecordingSystemAudio = value); }
    public bool Microphone { get => settings.RecordingMicrophone; set => Set(() => settings.RecordingMicrophone = value); }
    public bool Countdown { get => settings.RecordingCountdown; set => Set(() => settings.RecordingCountdown = value); }

    /// Region / full-screen recordings: the only app whose sound is recorded (its process name, e.g. "chrome"); null records all sound.
    public string? AudioApp { get => settings.RecordingAudioApp; set => Set(() => settings.RecordingAudioApp = value); }

    /// Window recordings: record only the window's own app (default) instead of all sound.
    public bool WindowAudioFromAppOnly { get => settings.RecordingWindowAudioAppOnly; set => Set(() => settings.RecordingWindowAudioAppOnly = value); }

    private void Set(Action change)
    {
        change();
        settings.Save();
        Changed?.Invoke();
    }

    /// The options for one recording. Throws <see cref="AudioUnavailableException"/> when sound is limited to an app
    /// that is not running, rather than silently recording everything (as on macOS).
    public RecordingOptions OptionsFor(RecordingTarget target)
    {
        int? processId = null;
        if (SystemAudio)
        {
            if (target is RecordingTarget.Window window)
            {
                if (WindowAudioFromAppOnly)
                {
                    NativeMethods.GetWindowThreadProcessId(window.Handle, out var pid);
                    processId = (int)pid;
                }
            }
            else if (AudioApp is string app)
            {
                processId = RunningApp.MainProcessId(app)
                    ?? throw new AudioUnavailableException($"設定成只錄「{RunningApp.DisplayName(app)}」的聲音，但它沒有在執行。請先打開它，或在錄影工具列把聲音來源改成「所有聲音」。為了不錄到其他聲音，這次沒有開始錄影。");
            }
        }
        return new RecordingOptions(FrameRates.Contains(FrameRate) ? FrameRate : 30, ShowsCursor, SystemAudio, Microphone, processId);
    }
}

/// Apps with a window, for the "只錄這個 App 的聲音" menu.
internal sealed record RunningApp(string ProcessName, string Name)
{
    /// Apps with a visible main window, by name, without 拾光 itself.
    public static IReadOnlyList<RunningApp> Current()
    {
        var own = Environment.ProcessId;
        var apps = new Dictionary<string, RunningApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == own || process.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(process.MainWindowTitle)) continue;
                    if (apps.ContainsKey(process.ProcessName)) continue;
                    apps[process.ProcessName] = new RunningApp(process.ProcessName, Describe(process));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }
        }
        return apps.Values.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static string Describe(Process process)
    {
        try
        {
            var description = process.MainModule?.FileVersionInfo.FileDescription;
            if (!string.IsNullOrWhiteSpace(description)) return description.Trim();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        return process.ProcessName;
    }

    /// The app's main process (the one with a window; its children, like a browser's audio process, are included in
    /// the capture), or null if it is not running.
    public static int? MainProcessId(string processName)
    {
        Process[] processes = Process.GetProcessesByName(processName);
        try
        {
            var withWindow = processes.FirstOrDefault(p => { try { return p.MainWindowHandle != IntPtr.Zero; } catch (InvalidOperationException) { return false; } });
            return (withWindow ?? processes.FirstOrDefault())?.Id;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    public static string DisplayName(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        try
        {
            return processes.Length > 0 ? Describe(processes[0]) : processName;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }
}
