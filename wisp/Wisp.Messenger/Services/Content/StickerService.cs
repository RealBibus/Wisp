using System.IO;
using Avalonia.Media.Imaging;

namespace Wisp.Services;

/// <summary>
/// Local emoji image pack (Assets/stickers: one PNG per emoji, file name = emoji name).
/// The emoji picker renders these images by matching the emoji name; sending still
/// uses the Unicode character. The Stickers tab is reserved for future sticker packs.
/// </summary>
public static class StickerService
{
    private const int MaxCachedImages = 512;

    private static Dictionary<string, string>? _pathsByName;
    private static readonly Dictionary<string, Bitmap?> ImageCache = new();
    private static readonly object Gate = new();

    public static Bitmap? ImageForName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string key = Normalize(name);
        lock (Gate)
        {
            _pathsByName ??= LoadPaths();
            if (ImageCache.TryGetValue(key, out Bitmap? cached)) return cached;

            Bitmap? bitmap = null;
            if (_pathsByName.TryGetValue(key, out string? path))
            {
                try { bitmap = new Bitmap(path); }
                catch (Exception ex) { AppLog.Warn("Emoji images: load failed for " + name + ": " + ex.Message); }
            }

            if (ImageCache.Count >= MaxCachedImages) ImageCache.Clear();
            ImageCache[key] = bitmap;
            return bitmap;
        }
    }

    private static Dictionary<string, string> LoadPaths()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "Assets", "stickers");
            if (!Directory.Exists(dir)) return result;
            foreach (string file in Directory.EnumerateFiles(dir, "*.png"))
                result[Normalize(Path.GetFileNameWithoutExtension(file))] = file;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Emoji images: scan failed: " + ex.Message);
        }
        return result;
    }

    private static string Normalize(string name)
        => new string(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
