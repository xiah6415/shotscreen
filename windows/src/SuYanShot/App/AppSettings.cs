using System.Text.Json;
using System.Text.Json.Serialization;
using SuYanShot.ClipboardHistory;

namespace SuYanShot.App;

/// Preferences that are not shortcuts, in %APPDATA%\SuYanShot\settings.json (macOS keeps the same ones in UserDefaults).
/// The folder keeps its old name so history and settings carry over from before the rename to 拾光, the way the macOS
/// app kept its bundle id.
internal sealed class AppSettings
{
    /// 初次設定 was finished or closed; it then opens only from the tray menu.
    public bool OnboardingCompleted { get; set; }

    public bool ClipboardEnabled { get; set; } = true;
    public int ClipboardLimit { get; set; } = 200;

    /// 手機分享 switch; sharing then starts with the app.
    public bool PhoneShareEnabled { get; set; }

    /// The `<name>.local` host name phones open.
    public string PhoneShareName { get; set; } = "glean";

    /// Only serve on networks in <see cref="PhoneShareHomeNetworks"/>.
    public bool PhoneShareHomeOnly { get; set; } = true;

    public List<NetworkIdentity> PhoneShareHomeNetworks { get; set; } = new();

    // Screen recording, as on macOS.
    public int RecordingFrameRate { get; set; } = 30;
    public bool RecordingShowsCursor { get; set; } = true;
    public bool RecordingSystemAudio { get; set; } = true;
    public bool RecordingMicrophone { get; set; }
    public bool RecordingCountdown { get; set; } = true;
    /// Process name of the only app whose sound region / full-screen recordings keep; null = all sound.
    public string? RecordingAudioApp { get; set; }
    public bool RecordingWindowAudioAppOnly { get; set; } = true;

    public bool UpdateAutomaticallyChecks { get; set; } = true;

    /// The version the user chose 略過這個版本 for; automatic checks stay quiet about it.
    public string? UpdateSkippedVersion { get; set; }

    public DateTimeOffset? UpdateLastCheck { get; set; }

    /// Developer override for testing updates against a local feed instead of GitHub.
    public string? UpdateFeedUrl { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SuYanShot", "settings.json");

    /// Where Save writes; the file it was loaded from.
    [JsonIgnore]
    public string FilePath { get; set; } = DefaultPath;

    public static AppSettings Load(string? path = null)
    {
        var file = path ?? DefaultPath;
        AppSettings settings;
        try
        {
            settings = File.Exists(file) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), Json) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            settings = new();
        }
        settings.FilePath = file;
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }
}
