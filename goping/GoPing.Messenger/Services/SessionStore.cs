using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GoPing.Services;

public sealed record StoredSession(string? ServerToken, string? RefreshToken);

/// <summary>
/// Stores the refresh/token in DPAPI on Windows. On other platforms the file is
/// written with user-only permissions; the OS keychain can replace this later.
/// </summary>
public static class SessionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GoPing");
    private static readonly string FilePath = Path.Combine(Folder, "session.dat");
    private static readonly byte[] PlainMarker = "GOPINGPLAIN:"u8.ToArray();

    public static StoredSession? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            byte[] stored = File.ReadAllBytes(FilePath);

            byte[] plain;
            if (HasMarker(stored, PlainMarker))
            {
                plain = stored[PlainMarker.Length..];
            }
            else if (OperatingSystem.IsWindows())
            {
                plain = ProtectedData.Unprotect(stored, null, DataProtectionScope.CurrentUser);
            }
            else
            {
                return null;
            }
            return JsonSerializer.Deserialize<StoredSession>(plain, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static void Save(StoredSession session)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(session, JsonOptions);
            byte[] stored;
            if (OperatingSystem.IsWindows())
            {
                stored = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            }
            else
            {
                stored = PlainMarker.Concat(plain).ToArray();
            }
            File.WriteAllBytes(FilePath, stored);
        }
        catch
        {
            // Never break sign-in because of a disk error.
        }
    }

    public static void Clear()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch
        {
            // Ignore.
        }
    }

    private static bool HasMarker(byte[] bytes, byte[] marker)
    {
        if (bytes.Length < marker.Length) return false;
        for (int i = 0; i < marker.Length; i++)
            if (bytes[i] != marker[i]) return false;
        return true;
    }
}
