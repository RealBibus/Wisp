using Avalonia.Platform;

namespace Wisp.Services;

public sealed record ChangelogSection(string Title, IReadOnlyList<string> Lines);

/// <summary>One-time in-app beta card with the full changelog.</summary>
public static class BetaBannerService
{
    private const string BannerVersion = UpdateService.ReleaseVersion;

    public static bool ShouldShow()
    {
        Version current = UpdateService.CurrentVersion;
        if (current.Major != 1 || current.Minor != 2) return false;

        AppSettings settings = AppSettingsStore.Load();
        return !string.Equals(settings.FirstRunBannerVersion, BannerVersion, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<ChangelogSection> LoadSections()
    {
        using Stream stream = AssetLoader.Open(new Uri("avares://Wisp/Assets/CHANGELOG.md"));
        using var reader = new StreamReader(stream);
        string markdown = reader.ReadToEnd().Replace("\r", string.Empty);

        var sections = new List<ChangelogSection>();
        var lines = new List<string>();
        string? title = null;

        void Flush()
        {
            if (title is not null && lines.Count > 0)
                sections.Add(new ChangelogSection(title, lines.ToArray()));
            lines.Clear();
        }

        foreach (string raw in markdown.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith("## "))
            {
                Flush();
                title = Plain(line[3..]);
                continue;
            }
            if (line.StartsWith("### "))
            {
                Flush();
                title = Plain(line[4..]);
                continue;
            }
            if (line.StartsWith("# "))
            {
                Flush();
                title = "Overview";
                continue;
            }
            if (line.StartsWith("|---")) continue;

            if (line.StartsWith("|"))
            {
                string[] cells = line.Trim('|').Split('|')
                    .Select(Plain)
                    .Where(cell => cell.Length > 0)
                    .ToArray();
                if (cells.Length > 0 && cells[0] == "Release") continue;
                if (cells.Length > 0) lines.Add(string.Join("  ·  ", cells));
                continue;
            }

            lines.Add(line.StartsWith("- ")
                ? "• " + Plain(line[2..])
                : Plain(line));
        }

        Flush();
        return sections;
    }

    private static string Plain(string value) =>
        value.Replace("**", string.Empty)
            .Replace("__", string.Empty)
            .Replace("`", string.Empty)
            .Trim();

    public static void MarkSeen()
    {
        AppSettings settings = AppSettingsStore.Load();
        settings.FirstRunBannerVersion = BannerVersion;
        AppSettingsStore.Save(settings);
    }
}
