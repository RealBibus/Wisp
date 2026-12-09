using System;
using System.Runtime.InteropServices;

namespace GoPing.Services;

/// <summary>Restores this process's own Windows audio session (volume + mute).
/// Windows persists per-app volume/mute in the mixer and re-applies it on every
/// launch: GoPing was stuck muted at 0% (sounds "played" silently until the
/// session was unmuted from outside). Runs once, best effort, always logged.</summary>
public static class AudioSessionUnlocker
{
    private static bool _done;

    public static void Unlock()
    {
        if (_done) return;
        _done = true;
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            // mmdevice aout (the VLC output the app uses) plays on the console role
            // of the default render device.
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out IMMDevice device) != 0)
            {
                AppLog.Warn("Sound: could not open the default audio endpoint.");
                return;
            }
            Guid iid = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iid, CLSCTX.CLSCTX_ALL, IntPtr.Zero, out object obj) != 0)
            {
                AppLog.Warn("Sound: could not activate the audio session manager.");
                return;
            }
            var manager = (IAudioSessionManager2)obj;
            // GUID_NULL + flags 0: this process's own default session.
            Guid empty = Guid.Empty;
            if (manager.GetSimpleAudioVolume(ref empty, 0, out ISimpleAudioVolume volume) != 0)
            {
                AppLog.Warn("Sound: could not get this process's audio session.");
                return;
            }
            volume.GetMute(out bool muted);
            volume.GetMasterVolume(out float level);
            Guid ctx = Guid.Empty;
            if (muted || level < 0.01f)
            {
                volume.SetMute(false, ref ctx);
                volume.SetMasterVolume(1.0f, ref ctx);
                AppLog.Info($"Sound: restored audio session (was {(muted ? "muted" : $"at {level:0%} volume")}).");
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Sound: audio session restore failed: " + ex.Message);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    private enum EDataFlow { eRender, eCapture, eAll }
    private enum ERole { eConsole, eMultimedia, eCommunications }
    private enum CLSCTX { CLSCTX_ALL = 23 }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int _0();
        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow flow, ERole role, out IMMDevice device);
        int _2(); int _3(); int _4(); int _5();
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, CLSCTX ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        int _1(); int _2(); int _3();
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        int _0();
        [PreserveSig]
        int GetSimpleAudioVolume(ref Guid sessionGuid, uint streamFlags, out ISimpleAudioVolume volume);
        int _2(); int _3(); int _4(); int _5(); int _6();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig]
        int SetMasterVolume(float level, ref Guid ctx);
        [PreserveSig]
        int GetMasterVolume(out float level);
        [PreserveSig]
        int SetMute(bool mute, ref Guid ctx);
        [PreserveSig]
        int GetMute(out bool mute);
    }
}
