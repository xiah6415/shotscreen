using System.Diagnostics;
using SuYanShot.Recording;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Xunit;

namespace SuYanShot.Tests;

/// Records the real screen and real system sound. A separate process plays a tone, so these also check that per-app
/// sound selection includes and excludes the right processes.
public sealed class LiveRecordingTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "SuYanShotTests", Guid.NewGuid().ToString("N"));
    private Process? player;

    public LiveRecordingTests() => Directory.CreateDirectory(folder);

    public void Dispose()
    {
        try { player?.Kill(); } catch (InvalidOperationException) { }
        player?.Dispose();
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// Starts PowerShell playing a 440 Hz tone for a few seconds and returns its process id. With
    /// <paramref name="detached"/> it is started through WMI, so it is not in this process's tree (which "all sound
    /// except 拾光" excludes, children included).
    private int PlayTone(double seconds = 6, bool detached = false)
    {
        var wav = Path.Combine(folder, "tone.wav");
        const int rate = 48_000;
        var samples = (int)(rate * seconds);
        using (var writer = new BinaryWriter(File.Create(wav)))
        {
            writer.Write("RIFF"u8); writer.Write(36 + samples * 2); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2);
            writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(samples * 2);
            for (var i = 0; i < samples; i++) writer.Write((short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 12000));
        }
        // WPF's MediaPlayer renders in this process through Media Foundation. SoundPlayer (PlaySound) is not used: newer
        // Windows builds play it in a shared "system sounds" stream that per-app capture does not see as the caller's.
        var play = $"Add-Type -AssemblyName PresentationCore; $m = New-Object System.Windows.Media.MediaPlayer; $m.Open([Uri]'{wav}'); $m.Play(); Start-Sleep -Seconds {Math.Ceiling(seconds) + 1}";
        if (detached)
        {
            var command = $"powershell.exe -NoProfile -STA -WindowStyle Hidden -Command \"{play}\"";
            using var launcher = Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -Command \"(Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{{CommandLine='{command.Replace("'", "''")}'}}).ProcessId\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
            var id = int.Parse(launcher.StandardOutput.ReadToEnd().Trim());
            launcher.WaitForExit();
            player = Process.GetProcessById(id);
        }
        else
        {
            player = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -STA -Command \"{play}\"")
            { CreateNoWindow = true, UseShellExecute = false })!;
        }
        Thread.Sleep(2500); // let it start playing
        return player.Id;
    }

    private static async Task<double> AudioLevel(string mp4)
    {
        var source = await StorageFile.GetFileFromPathAsync(mp4);
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(mp4)!);
        var wav = await folder.CreateFileAsync("check.wav", CreationCollisionOption.ReplaceExisting);
        var transcoder = new MediaTranscoder();
        var prepared = await transcoder.PrepareFileTranscodeAsync(source, wav, MediaEncodingProfile.CreateWav(AudioEncodingQuality.High));
        Assert.True(prepared.CanTranscode, prepared.FailureReason.ToString());
        await prepared.TranscodeAsync();
        return Rms(await File.ReadAllBytesAsync(wav.Path));
    }

    private static double Rms(byte[] wav)
    {
        // Skip to the "data" chunk; Media Foundation writes a longer header than the classic 44 bytes.
        var offset = 12;
        while (offset + 8 <= wav.Length && !(wav[offset] == 'd' && wav[offset + 1] == 'a' && wav[offset + 2] == 't' && wav[offset + 3] == 'a'))
            offset += 8 + BitConverter.ToInt32(wav, offset + 4);
        var data = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(wav.AsSpan(Math.Min(wav.Length, offset + 8)));
        double sum = 0;
        foreach (var s in data) sum += (double)s * s;
        return Math.Sqrt(sum / Math.Max(1, data.Length));
    }

    private async Task<string> Record(RecordingOptions options, int milliseconds = 2000)
    {
        var path = Path.Combine(folder, $"rec-{Guid.NewGuid():N}.mp4");
        var region = new Rectangle(Screen.PrimaryScreen!.Bounds.Location, new Size(640, 360));
        var recorder = await ScreenRecorder.Start(new RecordingTarget.Region(region), options, path);
        Exception? failure = null;
        recorder.Failed += ex => failure = ex;
        await Task.Delay(milliseconds);
        var result = await recorder.Stop();
        Assert.Null(failure);
        return result;
    }

    [Fact]
    public async Task RecordsTheScreenForTheRightLength()
    {
        var path = await Record(new RecordingOptions(30, true, false, false, null));
        Assert.Equal(new Size(640, 360), await VideoFile.FrameSize(path));
        Assert.InRange((await VideoFile.Duration(path)).TotalSeconds, 1.6, 2.6);
    }

    [Fact]
    public async Task PauseRemovesThePausedStretch()
    {
        var path = Path.Combine(folder, "paused.mp4");
        var recorder = await ScreenRecorder.Start(new RecordingTarget.Region(new Rectangle(0, 0, 320, 240)), new RecordingOptions(30, false, false, false, null), path);
        await Task.Delay(1000);
        recorder.Pause();
        await Task.Delay(1500);
        recorder.Resume();
        await Task.Delay(1000);
        await recorder.Stop();
        Assert.InRange((await VideoFile.Duration(path)).TotalSeconds, 1.6, 2.6);
    }

    [Fact]
    public async Task RecordsAllSystemSound()
    {
        PlayTone(detached: true);
        var level = await AudioLevel(await Record(new RecordingOptions(30, false, true, false, null)));
        Assert.True(level > 500, $"expected the tone, RMS was {level:F0}");
    }

    [Fact]
    public async Task RecordsOnlyTheChosenApp()
    {
        var pid = PlayTone();
        var chosen = await AudioLevel(await Record(new RecordingOptions(30, false, true, false, pid)));
        Assert.True(chosen > 500, $"expected the player's tone, RMS was {chosen:F0}");
        var explorer = Process.GetProcessesByName("explorer").First().Id;
        var other = await AudioLevel(await Record(new RecordingOptions(30, false, true, false, explorer)));
        Assert.True(other < 100, $"another app's recording should be silent, RMS was {other:F0}");
    }
}
