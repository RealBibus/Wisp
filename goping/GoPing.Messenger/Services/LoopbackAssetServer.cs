using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GoPing.Services;

/// <summary>
/// Serves a small folder of static assets from 127.0.0.1. Browsers treat localhost
/// as a secure context, so WebView getUserMedia works without a virtual-host mapping.
/// </summary>
public sealed class LoopbackAssetServer : IDisposable
{
    private readonly string _root;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private int _port;

    public LoopbackAssetServer(string assetsDirectory)
    {
        _root = Path.GetFullPath(assetsDirectory);
    }

    public Uri BaseUri => new("http://127.0.0.1:" + _port + "/");

    public async Task StartAsync()
    {
        if (_listener is not null) return;

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        _acceptLoop = AcceptLoopAsync(_cts.Token);
        await Task.CompletedTask;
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
            AppLog.Error("Local voice asset server stopped: " + ex.Message);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            using (client)
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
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

                string method = parts[0];
                string path = parts[1].Split('?', 2)[0];
                string relative = Uri.UnescapeDataString(path.TrimStart('/')).Replace('\\', '/');
                string fullPath = Path.GetFullPath(Path.Combine(_root, relative));
                bool insideRoot = fullPath.Equals(_root, StringComparison.OrdinalIgnoreCase)
                    || fullPath.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

                byte[] body = insideRoot && File.Exists(fullPath)
                    ? await File.ReadAllBytesAsync(fullPath, token).ConfigureAwait(false)
                    : Encoding.UTF8.GetBytes("Not found");
                string contentType = ContentTypeFor(fullPath);
                string status = insideRoot && File.Exists(fullPath) ? "200 OK" : "404 Not Found";

                byte[] headers = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status}\r\n" +
                    $"Content-Type: {contentType}\r\n" +
                    $"Content-Length: {body.Length}\r\n" +
                    "Cache-Control: no-store\r\n" +
                    "Connection: close\r\n\r\n");
                await stream.WriteAsync(headers, token).ConfigureAwait(false);
                if (!string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
                    await stream.WriteAsync(body, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
            }
        }
        catch
        {
            // A cancelled request during shutdown is normal.
        }
    }

    private static string ContentTypeFor(string path)
        => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".svg" => "image/svg+xml",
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
    }
}
