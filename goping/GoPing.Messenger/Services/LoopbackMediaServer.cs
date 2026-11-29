using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GoPing.Services;

/// <summary>
/// Serves the currently previewed media file over http://127.0.0.1 so WebView2
/// loads it without going through a system proxy that may not reach the chat server.
/// Range responses are supported so the player can seek and report duration.
/// </summary>
public sealed class LoopbackMediaServer : IDisposable
{
    private readonly object _gate = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private int _port;
    private string? _filePath;
    private readonly string _playerPath = Path.Combine(
        AppContext.BaseDirectory, "Assets", "media", "player.html");

    public Uri BaseUri => new("http://127.0.0.1:" + _port + "/");
    public Uri PlayerUri => new(BaseUri, "player.html");

    public Task StartAsync()
    {
        if (_listener is not null) return Task.CompletedTask;

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        _acceptLoop = AcceptLoopAsync(_cts.Token);
        return Task.CompletedTask;
    }

    /// <summary>Points the server at a local file and returns its loopback URL.</summary>
    public Uri Serve(string filePath)
    {
        lock (_gate)
        {
            _filePath = Path.GetFullPath(filePath);
        }
        return new Uri(BaseUri, "media" + Path.GetExtension(_filePath).ToLowerInvariant());
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        TcpListener listener = _listener!;
        try
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }

                _ = Task.Run(() => HandleClientAsync(client, token), token);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Local media server stopped: " + ex.Message);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            using (client)
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 15000;
                NetworkStream stream = client.GetStream();

                var request = new StringBuilder();
                byte[] buffer = new byte[4096];
                while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                    if (read <= 0) return;
                    request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    if (request.Length > 32768) return;
                }

                string[] lines = request.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0) return;
                string[] parts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return;
                string path = parts[1].Split('?', 2)[0].TrimStart('/');

                bool isPlayer = string.Equals(path, "player.html", StringComparison.OrdinalIgnoreCase)
                    && File.Exists(_playerPath);
                string? filePath;
                lock (_gate) filePath = _filePath;
                string? resolvedPath = isPlayer
                    ? _playerPath
                    : filePath is not null
                      && path.StartsWith("media", StringComparison.OrdinalIgnoreCase)
                      && File.Exists(filePath)
                        ? filePath
                        : null;
                if (resolvedPath is null)
                {
                    await WriteResponseAsync(stream, "404 Not Found", "text/plain",
                        Encoding.UTF8.GetBytes("Not found"), null, token).ConfigureAwait(false);
                    return;
                }

                string contentType = ContentTypeFor(resolvedPath);
                long length = new FileInfo(resolvedPath).Length;
                long start = 0;
                long end = length - 1;
                bool partial = false;

                string? rangeHeader = lines.FirstOrDefault(l =>
                    l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(rangeHeader) && TryParseRange(rangeHeader, length, out long from, out long to))
                {
                    start = from;
                    end = to;
                    partial = true;
                }

                var body = new byte[(int)(end - start + 1)];
                using (var fs = new FileStream(resolvedPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    fs.Position = start;
                    int readTotal = 0;
                    while (readTotal < body.Length)
                    {
                        int read = await fs.ReadAsync(body.AsMemory(readTotal, body.Length - readTotal), token).ConfigureAwait(false);
                        if (read <= 0) break;
                        readTotal += read;
                    }
                    if (readTotal < body.Length) Array.Resize(ref body, readTotal);
                }

                string status = partial ? "206 Partial Content" : "200 OK";
                string? contentRange = partial
                    ? $"bytes {start}-{end}/{length}"
                    : null;
                await WriteResponseAsync(stream, status, contentType, body, contentRange, token)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
            // A cancelled request during shutdown or a closed browser connection is normal.
        }
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        string status,
        string contentType,
        byte[] body,
        string? contentRange,
        CancellationToken token)
    {
        var headers = new StringBuilder();
        headers.Append("HTTP/1.1 ").Append(status).Append("\r\n")
            .Append("Content-Type: ").Append(contentType).Append("\r\n")
            .Append("Accept-Ranges: bytes\r\n");
        if (contentRange is not null)
            headers.Append("Content-Range: ").Append(contentRange).Append("\r\n");
        headers.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n")
            .Append("Cache-Control: no-store\r\n")
            .Append("Connection: close\r\n\r\n");

        byte[] headerBytes = Encoding.ASCII.GetBytes(headers.ToString());
        await stream.WriteAsync(headerBytes, token).ConfigureAwait(false);
        await stream.WriteAsync(body, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private static bool TryParseRange(string header, long length, out long start, out long end)
    {
        start = 0;
        end = Math.Max(0, length - 1);
        string value = header[(header.IndexOf(':') + 1)..].Trim();
        if (!value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;

        string spec = value[6..].Trim();
        int dash = spec.IndexOf('-');
        if (dash < 0) return false;

        string fromText = spec[..dash].Trim();
        string toText = spec[(dash + 1)..].Trim();
        if (fromText.Length == 0)
        {
            if (!long.TryParse(toText, out long suffix) || suffix <= 0) return false;
            start = Math.Max(0, length - suffix);
            return true;
        }
        if (!long.TryParse(fromText, out start) || start < 0 || start >= length) return false;
        if (toText.Length > 0 && long.TryParse(toText, out long parsedEnd) && parsedEnd >= start)
            end = Math.Min(parsedEnd, length - 1);
        return true;
    }

    private static string ContentTypeFor(string path)
        => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".mp4" or ".m4v" => "video/mp4",
            ".webm" => "video/webm",
            ".ogg" => "video/ogg",
            ".mp3" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".wav" => "audio/wav",
            _ => "application/octet-stream"
        };

    public void Dispose()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
        _acceptLoop = null;
        lock (_gate) _filePath = null;
    }
}
