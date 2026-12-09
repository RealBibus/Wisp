using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GoPing.Models;

namespace GoPing.Services;

public sealed class AppSettings
{
    public bool RaiseWindowOnIncomingCall { get; set; } = true;
    public bool ShowMessageNotifications { get; set; } = true;
    public bool MicrophonePermissionGranted { get; set; }
    public int ScreenShareFps { get; set; } = 60;
    public string ScreenCaptureMode { get; set; } = "Auto";
    public string ScreenShareQuality { get; set; } = "HD";
    /// <summary>Draw the mouse cursor into shared frames (DXGI duplication does
    /// not composite it by itself).</summary>
    public bool ScreenShareShowCursor { get; set; } = true;
    public bool UseBetaUpdates { get; set; }

    private string _updateGitHubRepo = UpdateService.DefaultGitHubRepo;
    /// <summary>Репозиторий обновлений захардкожен в UpdateService; старые пустые значения чинятся сами.</summary>
    public string UpdateGitHubRepo
    {
        get => _updateGitHubRepo;
        set => _updateGitHubRepo = string.IsNullOrWhiteSpace(value)
            ? UpdateService.DefaultGitHubRepo
            : value.Trim();
    }

    public List<ServerEntry> Servers { get; set; } = new();
    public string ActiveServerId { get; set; } = string.Empty;
    /// <summary>Legacy toggle kept for settings-file compatibility; typing is a release feature now.</summary>
    public bool ExperimentalTyping { get; set; }
    /// <summary>Legacy toggle kept for settings-file compatibility; superseded by NotificationStyle.</summary>
    public bool NativeNotifications { get; set; } = true;
    /// <summary>"Native" — own toast cards bottom-right; "System" — Windows notifications.</summary>
    public string NotificationStyle { get; set; } = "Native";
    /// <summary>Max toast cards visible at once; extra notifications are dropped.</summary>
    public int MaxVisibleNotifications { get; set; } = 3;
    /// <summary>When true, toast bodies show "Text" instead of the message content.</summary>
    public bool HideMessageTextInNotifications { get; set; }
    public bool DarkTheme { get; set; }
    /// <summary>Chat background preset: empty, black, black-gradient, white or white-gradient.</summary>
    public string ChatBackground { get; set; } = string.Empty;
    /// <summary>Black overlay opacity on top of the chat wallpaper, 0..0.8.</summary>
    public double ChatBackgroundDim { get; set; } = 0.18;
    /// <summary>Wallpaper blur radius in pixels, 0 means no blur.</summary>
    public int ChatBackgroundBlurAmount { get; set; }
    public bool ChatBackgroundMotion { get; set; } = true;
    public int MaxTextLength { get; set; } = 4000;
    public int MaxVoiceSeconds { get; set; } = 300;
    public int MaxCallMinutes { get; set; }
    public long MaxFileBytes { get; set; } = 524288000;
    /// <summary>Общая скорость воспроизведения голосовых, как в Telegram.</summary>
    public double VoiceSpeed { get; set; } = 1;
    /// <summary>Когда выключено, медиа (фото/видео) и файлы не скачиваются сами:
    /// в чате показывается заглушка с кнопкой скачивания.</summary>
    public bool AutoDownloadMedia { get; set; } = true;

    /// <summary>Returns the selected server, or null when no server is selected.</summary>
    public ServerEntry? ActiveServer
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ActiveServerId)) return null;
            return Servers?.FirstOrDefault(s =>
                string.Equals(s.Id, ActiveServerId, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Adds or replaces a server and persists the change immediately.</summary>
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

    /// <summary>Removes a server and clears the active selection when needed.</summary>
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

    /// <summary>Selects the active server and persists the change immediately.</summary>
    public void SetActiveServer(string serverId)
    {
        ActiveServerId = serverId?.Trim() ?? string.Empty;
        AppSettingsStore.Save(this);
    }

    /// <summary>Applies server-provided limits while keeping safe values.</summary>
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
                "GoPing");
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
            // Brief retry: another instance may hold the file for a moment.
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
            // Write on a background thread: a blocked filesystem (antivirus scan,
            // oplock held by a frozen second instance) must never freeze the UI
            // thread — a TwoWay binding can call Save right on DataContext attach.
            Task.Run(() => WriteSettings(json));
            LogSaveStorm();
        }
        catch
        {
            // ignore - settings are best-effort
        }
    }

    private static int _saveCount;
    private static int _savesSinceStormLog;
    private static long _lastStormLogMs = -10_000;

    /// <summary>Diagnostics for the "second window login hang": a genuine save
    /// storm (several saves per second) is logged once per second. A normal
    /// one-save-per-event flow used to spam the console with stack traces.</summary>
    private static void LogSaveStorm()
    {
        int n = Interlocked.Increment(ref _saveCount);
        Interlocked.Increment(ref _savesSinceStormLog);
        long now = Environment.TickCount64;
        if (now - _lastStormLogMs >= 1000 && Interlocked.Exchange(ref _lastStormLogMs, now) != now)
        {
            int burst = Interlocked.Exchange(ref _savesSinceStormLog, 0);
            if (burst >= 3)
                GoPing.Services.AppLog.Warn($"settings save storm: {burst} saves in the last second (total #{n})");
        }
    }

    private static void WriteSettings(string json)
    {
        try
        {
            string path = SettingsPath;
            string tmp = path + ".tmp";
            // Atomic replace via temp file: a concurrent reader (Load in another
            // instance) never sees a half-written JSON.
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
            // ignore - settings are best-effort
        }
    }
}
