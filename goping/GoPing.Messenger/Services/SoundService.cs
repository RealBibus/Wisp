using System.IO;
using LibVLCSharp.Shared;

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

/// <summary>UI sounds from Assets/Sounds, played through LibVLC so overlapping
/// sounds (e.g. a notify blip while a ringtone loops) use independent channels.</summary>
public static class SoundService
{
    private static readonly object Gate = new();
    private static LibVLC? _libVlc;
    private static readonly Dictionary<AppSound, MediaPlayer> Players = new();
    private static MediaPlayer? _ringtonePlayer;

    private static LibVLC Vlc => _libVlc ??= new LibVLC("--no-video-title-show", "--aout=directsound");

    private static string PathFor(AppSound sound) => Path.Combine(AppContext.BaseDirectory,
        "Assets", "Sounds", sound switch
        {
            AppSound.Send => "send.wav",
            AppSound.Receive => "receive.wav",
            AppSound.Notify => "notify.wav",
            _ => "ringtone.wav",
        });

    public static void Play(AppSound sound)
    {
        try
        {
            string path = PathFor(sound);
            if (!File.Exists(path)) return;
            lock (Gate)
            {
                if (!Players.TryGetValue(sound, out MediaPlayer? player))
                    Players[sound] = player = new MediaPlayer(Vlc);
                using Media media = new(Vlc, new Uri(path));
                player.Media = media;
                player.Play();
            }
        }
        catch
        {
            // Sounds are decorative; never let them break the flow.
        }
    }

    public static void StartRingtone()
    {
        try
        {
            string path = PathFor(AppSound.Ringtone);
            if (!File.Exists(path)) return;
            lock (Gate)
            {
                _ringtonePlayer ??= new MediaPlayer(Vlc);
                using Media media = new(Vlc, new Uri(path));
                // Loop until StopRingtone: :input-repeat replays endlessly.
                media.AddOption(":input-repeat=65535");
                _ringtonePlayer.Media = media;
                _ringtonePlayer.Play();
            }
        }
        catch
        {
            // Sounds are decorative; never let them break the flow.
        }
    }

    public static void StopRingtone()
    {
        try
        {
            lock (Gate)
            {
                _ringtonePlayer?.Stop();
                _ringtonePlayer?.Media?.Dispose();
                _ringtonePlayer.Media = null;
            }
        }
        catch
        {
            // Ignore.
        }
    }
}
