using System.Diagnostics;
using System.IO;

namespace Wisp.Services;

/// <summary>Moves existing GoPing users to Wisp without losing settings or the saved session.</summary>
public static class LegacyMigration
{
    public static void MigrateFromGoPing()
    {
        try
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string source = Path.Combine(local, "GoPing");
            string target = Path.Combine(local, "Wisp");
            if (!Directory.Exists(source)) return;

            Directory.CreateDirectory(target);
            CopyIfMissing(Path.Combine(source, "settings.json"), Path.Combine(target, "settings.json"));
            CopyIfMissing(Path.Combine(source, "session.dat"), Path.Combine(target, "session.dat"));
        }
        catch
        {
            // Migration is best-effort; an existing Wisp profile always wins.
        }
    }

    public static bool RestartGoPingAsWispIfNeeded()
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return false;
            string? processPath = Environment.ProcessPath;
            if (processPath is null || !string.Equals(
                    Path.GetFileNameWithoutExtension(processPath), "GoPing",
                    StringComparison.OrdinalIgnoreCase)) return false;

            string wispExe = Path.Combine(AppContext.BaseDirectory, "Wisp.exe");
            if (!File.Exists(wispExe)) return false;

            Process.Start(new ProcessStartInfo
            {
                FileName = wispExe,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void CopyIfMissing(string source, string target)
    {
        if (File.Exists(source) && !File.Exists(target))
            File.Copy(source, target, overwrite: false);
    }
}
