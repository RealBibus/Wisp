using System.IO;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;

namespace GoPing.Services;

internal sealed record EmojiEntry(int Number, string Token, string FilePath);

/// <summary>Local emoji pack from the emojiP folder, decoded into Avalonia bitmaps.</summary>
internal static class EmojiCatalog
{
    private const int MaxCachedImages = 256;

    private static readonly Regex FileNameRegex = new(@"^image\s+(\d+)\.svg$", RegexOptions.Compiled);
    private static readonly Dictionary<int, Bitmap?> ImageCache = new();
    private static Dictionary<int, string>? _unicodeMap;
    private static Dictionary<string, int>? _unicodeToNumber;

    public static void ClearCache()
    {
        lock (ImageCache) ImageCache.Clear();
    }

    public static bool IsInstalled => DirectoryPath is not null;

    public static string? DirectoryPath { get; } = FindDirectory();

    public static IReadOnlyList<EmojiEntry> Entries => _entries ??= Load();
    private static List<EmojiEntry>? _entries;

    private static List<EmojiEntry> Load()
    {
        var result = new List<EmojiEntry>();
        if (DirectoryPath is null) return result;
        try
        {
            foreach (string file in Directory.EnumerateFiles(DirectoryPath, "image *.svg"))
            {
                Match match = FileNameRegex.Match(Path.GetFileName(file));
                if (match.Success && int.TryParse(match.Groups[1].Value, out int number))
                    result.Add(new EmojiEntry(number, $":emoji_{number}:", file));
            }
        }
        catch
        {
            return result;
        }
        result.Sort((a, b) => a.Number.CompareTo(b.Number));
        return result;
    }

    private static string? FindDirectory()
    {
        string start = AppContext.BaseDirectory;
        string nextToExe = Path.Combine(start, "emojiP");
        if (Directory.Exists(nextToExe)) return nextToExe;

        for (DirectoryInfo? dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            string projectFolder = Path.Combine(dir.FullName, "GoPing.Messenger", "emojiP");
            if (Directory.Exists(projectFolder)) return projectFolder;
            string plainFolder = Path.Combine(dir.FullName, "emojiP");
            if (Directory.Exists(plainFolder)) return plainFolder;
        }
        return null;
    }

    private static void EnsureUnicodeMap()
    {
        if (_unicodeMap is not null) return;
        _unicodeMap = new Dictionary<int, string>();
        _unicodeToNumber = new Dictionary<string, int>(StringComparer.Ordinal);

        if (DirectoryPath is null) return;
        string mapPath = Path.Combine(DirectoryPath, "emoji-map.txt");
        if (!File.Exists(mapPath)) return;
        try
        {
            foreach (string raw in File.ReadAllLines(mapPath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                if (int.TryParse(line[..eq].Trim(), out int key)
                    && line[(eq + 1)..].Trim() is { Length: > 0 } value)
                {
                    _unicodeMap[key] = value;
                    _unicodeToNumber[value] = key;
                }
            }
        }
        catch
        {
            _unicodeMap.Clear();
            _unicodeToNumber.Clear();
        }
    }

    public static string? GetUnicode(int number)
    {
        EnsureUnicodeMap();
        return _unicodeMap!.TryGetValue(number, out string? unicode) ? unicode : null;
    }

    public static bool TryGetNumberForUnicode(string unicode, out int number)
    {
        EnsureUnicodeMap();
        return _unicodeToNumber!.TryGetValue(unicode, out number);
    }

    public static Bitmap? GetImage(int number)
    {
        if (ImageCache.TryGetValue(number, out Bitmap? cached)) return cached;

        Bitmap? image = null;
        EmojiEntry? entry = Entries.FirstOrDefault(e => e.Number == number);
        if (entry is not null)
        {
            try
            {
                string svg = File.ReadAllText(entry.FilePath);
                int start = svg.IndexOf("base64,", StringComparison.Ordinal);
                if (start >= 0)
                {
                    start += "base64,".Length;
                    int end = svg.IndexOfAny(new[] { '"', '\'', '<', '\r', '\n' }, start);
                    if (end < 0) end = svg.Length;
                    byte[] bytes = Convert.FromBase64String(svg[start..end]);
                    image = new Bitmap(new MemoryStream(bytes));
                }
            }
            catch
            {
                image = null;
            }
        }

        if (ImageCache.Count >= MaxCachedImages) ImageCache.Clear();
        ImageCache[number] = image;
        return image;
    }
}
