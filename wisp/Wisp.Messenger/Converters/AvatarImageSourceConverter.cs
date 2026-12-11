using System.Collections.Concurrent;
using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;

namespace Wisp.Converters;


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
            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
            Wisp.Services.WireCrypto.Apply(request);
            using HttpResponseMessage response = Http.SendAsync(request).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            byte[] sealedBytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            // Ignis Cloud: аватары приходят в ign2-конверте сессионного ключа.
            byte[] bytes = Wisp.Services.WireCrypto.OpenIfSealed("GET", url, sealedBytes);
            using Stream stream = new MemoryStream(bytes);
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
