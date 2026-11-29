using System.Collections.Concurrent;
using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;

namespace GoPing.Converters;

/// <summary>Loads a remote avatar into an Avalonia bitmap with a small in-memory cache.</summary>
public sealed class AvatarImageSourceConverter : IValueConverter
{
    private static readonly ConcurrentDictionary<string, Bitmap?> Cache = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string url || string.IsNullOrWhiteSpace(url)) return null;
        if (Cache.TryGetValue(url, out Bitmap? cached)) return cached;

        Bitmap? bitmap = null;
        try
        {
            using HttpResponseMessage response = Http.GetAsync(url).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            using Stream stream = response.Content.ReadAsStream();
            bitmap = new Bitmap(stream);
        }
        catch
        {
            bitmap = null;
        }
        if (Cache.Count > 128) Cache.Clear();
        Cache[url] = bitmap;
        return bitmap;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => BindingOperations.DoNothing;
}
