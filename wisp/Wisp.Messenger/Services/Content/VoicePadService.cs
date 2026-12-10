using System.IO;
using LibVLCSharp.Shared;

namespace Wisp.Services;

public static class VoicePadService
{
    public static readonly (string Id, string Title, string Icon)[] Sounds =
    {
        ("golfclap", "Golf clap", "👏"),
        ("joke_drum_effect", "Ba-dum-tss", "🥁"),
        ("quack_5", "Quack", "🦆"),
    };

    private static readonly object Gate = new();
    private static LibVLC? _libVlc;
    private static MediaPlayer? _player;

    public static void Play(string id)
    {
        string? path = PathFor(id);
        if (path is null) return;
        try
        {
            lock (Gate)
            {
                _libVlc ??= new LibVLC("--no-video-title-show", "--quiet");
                _player ??= new MediaPlayer(_libVlc);
                _player.Stop();
                _player.Media = new Media(_libVlc, new Uri(path));
                _player.Play();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("VoicePad: play failed for " + id + ": " + ex.Message);
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            try { _player?.Stop(); } catch { }
        }
    }

    private static string? PathFor(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Contains('/') || id.Contains('\\') || id.Contains(".."))
            return null;
        string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", "voicepad", id + ".mp3");
        return File.Exists(path) ? path : null;
    }
}
