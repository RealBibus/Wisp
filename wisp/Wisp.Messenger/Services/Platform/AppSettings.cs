using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Wisp.Models;

namespace Wisp.Services;

public sealed class AppSettings
{
    public bool RaiseWindowOnIncomingCall { get; set; } = true;
    public bool ShowMessageNotifications { get; set; } = true;
    public bool MicrophonePermissionGranted { get; set; }
    public int ScreenShareFps { get; set; } = 60;
    public string ScreenCaptureMode { get; set; } = "Auto";
    public string ScreenShareQuality { get; set; } = "HD";


    public bool ScreenShareShowCursor { get; set; } = true;
    public bool UseBetaUpdates { get; set; }
    public string FirstRunBannerVersion { get; set; } = string.Empty;
    public bool LaunchOnStartup { get; set; }

    private string _updateGitHubRepo = UpdateService.DefaultGitHubRepo;

    public string UpdateGitHubRepo
    {
        get => _updateGitHubRepo;
        set => _updateGitHubRepo = string.IsNullOrWhiteSpace(value)
            ? UpdateService.DefaultGitHubRepo
            : value.Trim();
    }

    public List<ServerEntry> Servers { get; set; } = new();
    public string ActiveServerId { get; set; } = string.Empty;

    public bool ExperimentalTyping { get; set; }

    public bool NativeNotifications { get; set; } = true;

    public string NotificationStyle { get; set; } = "Native";

    public int MaxVisibleNotifications { get; set; } = 3;

    public bool HideMessageTextInNotifications { get; set; }
    public bool DarkTheme { get; set; }

    public string ChatBackground { get; set; } = string.Empty;

    public double ChatBackgroundDim { get; set; } = 0.18;

    public int ChatBackgroundBlurAmount { get; set; }
    public bool ChatBackgroundMotion { get; set; } = true;
    public int MaxTextLength { get; set; } = 4000;
    public int MaxVoiceSeconds { get; set; } = 300;
    public int MaxCallMinutes { get; set; }
    public long MaxFileBytes { get; set; } = 524288000;

    public double VoiceSpeed { get; set; } = 1;


    public bool AutoDownloadMedia { get; set; } = true;


    public ServerEntry? ActiveServer
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ActiveServerId)) return null;
            return Servers?.FirstOrDefault(s =>
                string.Equals(s.Id, ActiveServerId, StringComparison.OrdinalIgnoreCase));
        }
    }


    public void AddOrUpdateServer(ServerEntry server)
    {
        if (server is null) return;
        Servers ??= new List<ServerEntry>();
        int index = Servers.FindIndex(s =>
            string.Equals(s.Id, server.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) Servers[index] = server;
        else Servers.Add(server);
        if (string.IsNullOrWhiteSpace(ActiveServerId)) ActiveServerId = server.Id;
        AppSettingsStore.Save(this);
    }


    public bool RemoveServer(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId) || Servers is null) return false;
        int index = Servers.FindIndex(s =>
            string.Equals(s.Id, serverId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;
        Servers.RemoveAt(index);
        if (string.Equals(ActiveServerId, serverId, StringComparison.OrdinalIgnoreCase))
            ActiveServerId = string.Empty;
        AppSettingsStore.Save(this);
        return true;
    }


    public void SetActiveServer(string serverId)
    {
        ActiveServerId = serverId?.Trim() ?? string.Empty;
        AppSettingsStore.Save(this);
    }


    public void ApplyLimits(LimitsConfig? limits)
    {
        if (limits is null) return;
        if (limits.MaxTextLength > 0) MaxTextLength = limits.MaxTextLength;
        if (limits.MaxVoiceSeconds > 0) MaxVoiceSeconds = limits.MaxVoiceSeconds;
        if (limits.MaxCallMinutes >= 0) MaxCallMinutes = limits.MaxCallMinutes;
        if (limits.MaxFileBytes > 0) MaxFileBytes = limits.MaxFileBytes;
        AppSettingsStore.Save(this);
    }
}

public static class AppSettingsStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static string SettingsPath
    {
        get
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Wisp");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "settings.json");
        }
    }

    public static AppSettings Load()
    {
        try
        {
            string path = SettingsPath;
            if (!File.Exists(path)) return new AppSettings();

            string? json = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    json = File.ReadAllText(path);
                    break;
                }
                catch (IOException) when (attempt < 2)
                {
                    Thread.Sleep(100);
                }
            }
            if (json is null) return new AppSettings();
            AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, Json);
            AppSettings settings = loaded ?? new AppSettings();
            settings.Servers ??= new List<ServerEntry>();
            if (settings.UpdateGitHubRepo.Contains("GoPing", StringComparison.OrdinalIgnoreCase))
                settings.UpdateGitHubRepo = UpdateService.DefaultGitHubRepo;
            return settings;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            settings.Servers ??= new List<ServerEntry>();
            string json = JsonSerializer.Serialize(settings, Json);



            Task.Run(() => WriteSettings(json));
            LogSaveStorm();
        }
        catch
        {

        }
    }

    private static int _saveCount;
    private static int _savesSinceStormLog;
    private static long _lastStormLogMs = -10_000;




    private static void LogSaveStorm()
    {
        int n = Interlocked.Increment(ref _saveCount);
        Interlocked.Increment(ref _savesSinceStormLog);
        long now = Environment.TickCount64;
        if (now - _lastStormLogMs >= 1000 && Interlocked.Exchange(ref _lastStormLogMs, now) != now)
        {
            int burst = Interlocked.Exchange(ref _savesSinceStormLog, 0);
            if (burst >= 3)
                Wisp.Services.AppLog.Warn($"settings save storm: {burst} saves in the last second (total #{n})");
        }
    }

    private static void WriteSettings(string json)
    {
        try
        {
            string path = SettingsPath;
            string tmp = path + ".tmp";


            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.Read))
                    using (var writer = new StreamWriter(fs))
                        writer.Write(json);
                    File.Move(tmp, path, true);
                    return;
                }
                catch (IOException) when (attempt < 5)
                {
                    Thread.Sleep(50 * (attempt + 1));
                }
            }
        }
        catch
        {

        }
    }
}
