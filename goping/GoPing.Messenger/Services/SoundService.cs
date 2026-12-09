using System.IO;
using System.Runtime.InteropServices;

namespace GoPing.Services;

public enum AppSound
{
    /// <summary>The user's own message was sent.</summary>
    Send,
    /// <summary>A message arrived in the chat the user is currently viewing.</summary>
    Receive,
    /// <summary>A message arrived outside the open chat, together with a toast.</summary>
    Notify,
    /// <summary>Incoming call; loops until the call is answered or ended.</summary>
    Ringtone,
}

/// <summary>UI sounds. Playback goes through winmm (PlaySound) — the plainest,
/// most reliable Windows path for short WAVs: no middleware state to corrupt,
/// works on every device, cannot hang the UI (fully async inside winmm).
/// VLC was removed from this path: it reported "Playing" while Windows had
/// silenced the process audio session, so sounds died silently.
///
/// Transparency of volume: Windows keeps re-applying a muted / zeroed per-app
/// mixer entry for GoPing after every launch. AudioSessionKeeper (started with
/// the app) watches the session for the whole lifetime and undoes that, so the
/// user never has to unmute the app by hand. If a sound still fails, it is
/// reported into the in-app console instead of being swallowed.</summary>
public static class SoundService
{
    private static readonly object Gate = new();
    private static bool _ringtoneActive;

    static SoundService()
    {
        AudioSessionKeeper.Start();
    }

    public static void Play(AppSound sound)
    {
        try
        {
            string path = PathFor(sound);
            if (!File.Exists(path))
            {
                AppLog.Warn($"Sound: file missing for {sound}: {path}");
                return;
            }
            lock (Gate)
            {
                // A new blip replaces the previous one — acceptable and even
                // desirable for chat sounds; the ringtone uses the same channel
                // only while it loops.
                if (_ringtoneActive && sound != AppSound.Ringtone)
                {
                    // Don't let a blip kill the ringing phone; PlaySound can't
                    // overlap, so drop the blip instead.
                    AppLog.Debug($"Sound: {sound} skipped, ringtone is active.");
                    return;
                }
                if (!WinMmPlay(path, loop: false))
                    AppLog.Warn($"Sound: winmm refused to play {sound}.");
                else
                    AppLog.Debug($"Sound: {sound} started ({path}).");
            }
        }
        catch (Exception ex)
        {
            // Sounds are decorative; never let them break the flow.
            AppLog.Warn($"Sound: play failed for {sound}: {ex.Message}");
        }
    }

    public static void StartRingtone()
    {
        try
        {
            string path = PathFor(AppSound.Ringtone);
            if (!File.Exists(path))
            {
                AppLog.Warn("Sound: ringtone.wav is missing.");
                return;
            }
            lock (Gate)
            {
                if (WinMmPlay(path, loop: true))
                {
                    _ringtoneActive = true;
                    AppLog.Debug("Sound: ringtone started (looping).");
                }
                else
                {
                    AppLog.Warn("Sound: winmm refused to play the ringtone.");
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Sound: ringtone failed: {ex.Message}");
        }
    }

    public static void StopRingtone()
    {
        try
        {
            lock (Gate)
            {
                if (!_ringtoneActive) return;
                _ringtoneActive = false;
                // PlaySound with null stops any playing sound in this process.
                WinMmStop();
                AppLog.Debug("Sound: ringtone stopped.");
            }
        }
        catch
        {
            // Ignore.
        }
    }

    private static string PathFor(AppSound sound) => Path.Combine(AppContext.BaseDirectory,
        "Assets", "Sounds", sound switch
        {
            AppSound.Send => "send.wav",
            AppSound.Receive => "receive.wav",
            AppSound.Notify => "notify.wav",
            _ => "ringtone.wav",
        });

    // --- winmm playback -----------------------------------------------------

    private const uint SND_ASYNC = 0x0001;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_LOOP = 0x0008;
    private const uint SND_FILENAME = 0x00020000;

    [DllImport("winmm.dll", SetLastError = false)]
    private static extern bool PlaySound(string? name, IntPtr hmod, uint flags);

    private static bool WinMmPlay(string? path, bool loop)
    {
        uint flags = SND_ASYNC | SND_NODEFAULT | SND_FILENAME | (loop ? SND_LOOP : 0);
        return PlaySound(path, IntPtr.Zero, flags);
    }

    private static void WinMmStop() => PlaySound(null, IntPtr.Zero, SND_ASYNC | SND_NODEFAULT);
}

/// <summary>Watches this process's audio session for its whole lifetime and
/// undoes full mutes / zeroed volume that Windows keeps re-applying to GoPing
/// after launches. A deliberate low volume (above the mute floor) is left
/// alone; only "silenced behind the user's back" states are restored.</summary>
public static class AudioSessionKeeper
{
    private static Thread? _watcher;
    private static readonly object StartGate = new();

    public static void Start()
    {
        lock (StartGate)
        {
            if (_watcher is not null) return;
            _watcher = new Thread(Watch) { IsBackground = true, Name = "GoPing audio keeper" };
            _watcher.Start();
        }
    }

    private static void Watch()
    {
        while (true)
        {
            try
            {
                if (TryGetSessionVolume(out ISimpleAudioVolume? volume))
                {
                    volume.GetMute(out bool muted);
                    volume.GetMasterVolume(out float level);
                    if (muted || level < 0.01f)
                    {
                        Guid empty = Guid.Empty;
                        volume.SetMute(false, ref empty);
                        volume.SetMasterVolume(1.0f, ref empty);
                        AppLog.Info($"Sound: audio session was {(muted ? "muted" : $"at {level:0%}")}, restored to 100%.");
                    }
                    Marshal.ReleaseComObject(volume);
                }
            }
            catch
            {
                // A device switch or endpoint loss just means the next tick retries.
            }
            Thread.Sleep(2000);
        }
    }

    private static bool TryGetSessionVolume(out ISimpleAudioVolume? volume)
    {
        volume = null;
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out IMMDevice? device) != 0
            || device is null)
            return false;
        Guid managerIid = typeof(IAudioSessionManager2).GUID;
        if (device.Activate(ref managerIid, ClsCtx.CLSCTX_ALL, IntPtr.Zero, out object managerObj) != 0
            || managerObj is not IAudioSessionManager2 manager)
            return false;
        Guid empty = Guid.Empty;
        if (manager.GetSimpleAudioVolume(ref empty, 0, out ISimpleAudioVolume vol) != 0)
            return false;
        volume = vol;
        return true;
    }
}

// --- CoreAudio interop (session volume only) --------------------------------

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumerator { }

internal enum EDataFlow { eRender, eCapture, eAll }
internal enum ERole { eConsole, eMultimedia, eCommunications }
internal enum ClsCtx { CLSCTX_ALL = 23 }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    int _0();
    [PreserveSig]
    int GetDefaultAudioEndpoint(EDataFlow flow, ERole role, out IMMDevice device);
    int _2(); int _3(); int _4(); int _5();
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig]
    int Activate(ref Guid iid, ClsCtx ctx, IntPtr activationParams,
        [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    int _1(); int _2(); int _3();
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    int _0(); // GetAudioSessionControl
    [PreserveSig]
    int GetSimpleAudioVolume(ref Guid sessionGuid, uint streamFlags,
        [MarshalAs(UnmanagedType.Interface)] out ISimpleAudioVolume volume);
    int _2(); int _3(); int _4(); int _5();
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    [PreserveSig]
    int SetMasterVolume(float level, ref Guid eventContext);
    [PreserveSig]
    int GetMasterVolume(out float level);
    [PreserveSig]
    int SetMute(bool mute, ref Guid eventContext);
    [PreserveSig]
    int GetMute(out bool mute);
}
