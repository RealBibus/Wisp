using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;

namespace Wisp.Services;

public enum RealtimeStatus
{
    Connected,
    Reconnecting,
    Failed
}





public sealed class RealtimeClient : IDisposable
{
    private const int MaxFailedAttempts = 5;

    private readonly ApiClient _api;
    private readonly Func<string, Task> _onEvent;
    private readonly Action<RealtimeStatus, int>? _onStatus;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConcurrentQueue<string> _pendingCallSignals = new();


    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private CancellationTokenSource _retrySignal = new();
    private readonly ManualResetEventSlim _resumeSignal = new(true);
    private volatile bool _paused;
    private ClientWebSocket? _socket;
    private NoiseClientTransport? _noise;
    private Task? _runner;
    private int _started;
    private int _failedAttempts;
    private bool _failureReported;

    public RealtimeClient(
        ApiClient api,
        Func<string, Task> onEvent,
        Action<RealtimeStatus, int>? onStatus = null)
    {
        _api = api;
        _onEvent = onEvent;
        _onStatus = onStatus;
    }

    public bool IsConnected => _socket?.State == WebSocketState.Open;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        _runner = Task.Run(RunAsync);
    }

    public void Reconnect()
    {
        CancellationTokenSource previous = Interlocked.Exchange(ref _retrySignal, new CancellationTokenSource());
        previous.Cancel();

        _failedAttempts = 0;
        _failureReported = false;
        try { _socket?.Abort(); } catch { }
    }

    public void Pause()
    {
        _paused = true;
        _resumeSignal.Reset();
        try { _socket?.Abort(); } catch { }
    }

    public void Resume()
    {
        _paused = false;
        _failedAttempts = 0;
        _failureReported = false;
        _resumeSignal.Set();
        Reconnect();
    }

    public async Task SendAsync(string json, CancellationToken ct = default)
    {
        ClientWebSocket? socket = _socket;
        bool isCallSignal = json.Contains("\"type\":\"call.", StringComparison.Ordinal);

        if (socket is null || socket.State != WebSocketState.Open)
        {
            if (isCallSignal)
            {
                _pendingCallSignals.Enqueue(json);
                DebugLog($"queue call signal (ws not open): {TrimForLog(json)}");
            }
            return;
        }

        try
        {
            await SendLockedAsync(socket, json, ct).ConfigureAwait(false);
            if (isCallSignal) DebugLog($"sent call signal: {TrimForLog(json)}");
        }
        catch (Exception ex) when (isCallSignal && !ct.IsCancellationRequested)
        {
            _pendingCallSignals.Enqueue(json);
            DebugLog($"queue call signal after send error: {ex.Message} :: {TrimForLog(json)}");
        }
    }

    private static void DebugLog(string message)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wisp");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "realtime-debug.log"),
                $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch { }
    }

    private static string TrimForLog(string json)
        => json.Length <= 180 ? json : json[..180] + "...";


    public async Task FlushPendingAsync(CancellationToken ct = default)
    {
        ClientWebSocket? socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open) return;

        while (_pendingCallSignals.TryDequeue(out string? json))
        {
            try
            {
                await SendLockedAsync(socket, json, ct).ConfigureAwait(false);
            }
            catch when (!ct.IsCancellationRequested)
            {
                _pendingCallSignals.Enqueue(json);
                return;
            }
        }
    }

    private async Task SendLockedAsync(ClientWebSocket socket, string json, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await SendFrameAsync(socket, json, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }






    private async Task PingLoopAsync(ClientWebSocket socket, CancellationToken token)
    {
        try
        {
            while (socket.State == WebSocketState.Open && !token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
                if (socket.State != WebSocketState.Open) return;
                await SendFrameAsync(socket, "{\"type\":\"ping\"}", token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {

        }
    }


    public void DropPendingSignals(string callId)
    {
        if (string.IsNullOrEmpty(callId)) return;
        int count = _pendingCallSignals.Count;
        for (int i = 0; i < count; i++)
        {
            if (!_pendingCallSignals.TryDequeue(out string? json)) break;
            if (!json.Contains(callId, StringComparison.Ordinal)) _pendingCallSignals.Enqueue(json);
        }
    }

    private async Task SendFrameAsync(ClientWebSocket socket, string json, CancellationToken ct, bool allowNoiseWrap = true)
    {
        // Noise-канал: шифруем фрейм, если хендшейк завершён.
        // Хендшейк-фреймы (noise.init / noise.fin) всегда идут в открытом виде.
        NoiseClientTransport? noise = allowNoiseWrap ? _noise : null;
        string payload = json;
        if (noise is { IsReady: true })
        {
            string? sealedFrame = noise.Seal(json);
            if (sealedFrame != null)
            {
                payload = "{\"type\":\"ne\",\"d\":\"" + sealedFrame + "\"}";
            }
        }
        byte[] bytes = Encoding.UTF8.GetBytes(payload);
        await socket.SendAsync(
            new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
    }

    private async Task RunAsync()
    {
        CancellationToken token = _lifetime.Token;
        int delayMs = 1000;

        while (!token.IsCancellationRequested)
        {
            if (_paused)
            {
                try { _resumeSignal.Wait(token); } catch (OperationCanceledException) { break; }
                continue;
            }

            ClientWebSocket? socket = null;
            try
            {
                string accessToken = await _api.GetAccessTokenAsync(token).ConfigureAwait(false);
                socket = new ClientWebSocket();


                socket.Options.Proxy = null;
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                _socket = socket;

                await socket.ConnectAsync(_api.BuildWebSocketUri(accessToken), token).ConfigureAwait(false);
                delayMs = 1000;
                _failedAttempts = 0;
                _failureReported = false;
                Report(RealtimeStatus.Connected);

                // Noise-канал клиент↔сервер: начинаем XX-хендшейк сразу после подключения
                _noise = null;
                try
                {
                    var bundleElement = await _api.GetNoiseServerAsync(token).ConfigureAwait(false);
                    NoiseClientTransport.ServerKeyBundle? keys = NoiseClientTransport.ParseBundle(bundleElement.GetRawText());
                    if (keys is { } bundle)
                    {
                        NoiseClientTransport transport = NoiseClientTransport.Start(bundle.X25519Public, bundle.XwingPublic);
                        _noise = transport;
                        await SendFrameAsync(socket, "{\"type\":\"noise.init\",\"m1\":\"" + transport.M1 + "\"}", token, allowNoiseWrap: false)
                            .ConfigureAwait(false);
                        DebugLog("noise: init sent (m1 " + transport.M1.Length + " b64 chars)");
                    }
                }
                catch (Exception noiseEx)
                {
                    DebugLog("noise handshake init failed: " + noiseEx.Message);
                    _noise = null;
                }


                await FlushPendingAsync(token).ConfigureAwait(false);
                await Task.Delay(50, token).ConfigureAwait(false);
                await FlushPendingAsync(token).ConfigureAwait(false);

                Task ping = PingLoopAsync(socket, token);
                await ReceiveLoopAsync(socket, token).ConfigureAwait(false);
                await ping.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {

            }
            finally
            {
                if (ReferenceEquals(_socket, socket)) _socket = null;
                socket?.Dispose();
                // REST-ключ Ignis Cloud привязан к WS-сессии — сбрасываем только свой контекст
                string? sid = Volatile.Read(ref _cloudSid);
                _cloudSid = null;
                _api.ClearCloudContext(sid);
            }

            if (token.IsCancellationRequested) break;
            if (_paused)
            {
                try { _resumeSignal.Wait(token); } catch (OperationCanceledException) { break; }
                delayMs = 1000;
                continue;
            }

            _failedAttempts++;
            if (_failedAttempts >= MaxFailedAttempts)
            {
                if (!_failureReported)
                {
                    Report(RealtimeStatus.Failed, _failedAttempts);
                    _failureReported = true;
                }
            }
            else
            {
                Report(RealtimeStatus.Reconnecting, _failedAttempts);
            }

            CancellationTokenSource signal = Volatile.Read(ref _retrySignal);
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, signal.Token);
                await Task.Delay(delayMs, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {

                delayMs = 1000;
                continue;
            }
            delayMs = Math.Min(delayMs * 2, 10_000);
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken token)
    {
        byte[] buffer = new byte[64 * 1024];

        while (socket.State == WebSocketState.Open && !token.IsCancellationRequested)
        {
            using var payload = new MemoryStream();
            WebSocketReceiveResult result;

            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) return;
                payload.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text) continue;

            string json = Encoding.UTF8.GetString(payload.GetBuffer(), 0, (int)payload.Length);
            try
            {
                // Noise-канал: служебные фреймы хендшейка и зашифрованные события
                NoiseClientTransport? noise = _noise;
                if (noise is not null && (json.Contains("\"noise.", StringComparison.Ordinal)
                                          || json.Contains("\"type\":\"ne\"", StringComparison.Ordinal)))
                {
                    string? converted = await HandleNoiseFrameAsync(socket, noise, json, token).ConfigureAwait(false);
                    if (converted is null) continue;
                    json = converted;
                }
                if (json.Contains("\"call.", StringComparison.Ordinal))
                {
                    string? dbgType = null;
                    try
                    {
                        using var dbg = System.Text.Json.JsonDocument.Parse(json);
                        dbgType = dbg.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
                    }
                    catch { }
                    CallLogger.Info($"ws event received type={dbgType} len={json.Length}");
                }
                await _onEvent(json).ConfigureAwait(false);
            }
            catch (Exception)
            {

            }
        }
    }

    /// <summary>Обрабатывает noise.accept / noise.ready / ne; возвращает расшифрованный JSON или null.</summary>
    private async Task<string?> HandleNoiseFrameAsync(ClientWebSocket socket, NoiseClientTransport noise, string json, CancellationToken token)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            string type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            switch (type)
            {
                case "noise.accept":
                {
                    string m2 = doc.RootElement.TryGetProperty("m2", out var m) ? m.GetString() ?? "" : "";
                    string m3 = noise.Accept(m2);
                    await _sendLock.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        // fin уходит БЕЗ шифрования: сервер ещё не может открыть ne-фреймы
                        await SendFrameAsync(socket, "{\"type\":\"noise.fin\",\"m3\":\"" + m3 + "\"}", token, allowNoiseWrap: false).ConfigureAwait(false);
                    }
                    finally
                    {
                        _sendLock.Release();
                    }
                    return null;
                }
                case "noise.ready":
                {
                    TrySetCloudContext(json, noise);
                    return null;
                }
                case "ne" when noise.IsReady:
                {
                    string d = doc.RootElement.TryGetProperty("d", out var dd) ? dd.GetString() ?? "" : "";
                    string? inner = noise.Open(d);
                    if (inner is null)
                    {
                        DebugLog("noise: ne open failed");
                        return null;
                    }
                    if (inner.Contains("\"noise.ready\"", StringComparison.Ordinal))
                    {
                        // Ignis Cloud: noise.ready приходит зашифрованным (ne) с sid сессии
                        TrySetCloudContext(inner, noise);
                        return null;
                    }
                    return inner;
                }
                default:
                    return json;
            }
        }
        catch (Exception ex)
        {
            DebugLog("noise: frame handling failed: " + ex.GetType().Name + " " + ex.Message);
            return null;
        }
    }

    /// <summary>Ignis Cloud: привязывает REST-ключ Noise-канала к sid WS-сессии.</summary>
    private string? _cloudSid;

    private void TrySetCloudContext(string json, NoiseClientTransport noise)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("sid", out var sidEl)
                && sidEl.GetString() is { Length: > 0 } sid
                && noise.RestKey is { } restKey)
            {
                _cloudSid = sid;
                _api.SetCloudContext(restKey, sid);
                DebugLog("ignis cloud: rest encryption enabled, sid=" + sid[..8]
                         + " keyFp=" + Wisp.Services.ApiClient.Fingerprint(restKey));
            }
        }
        catch
        {
        }
    }

    private void Report(RealtimeStatus status, int attempt = 0)
    {
        if (_onStatus is null) return;
        try
        {
            _onStatus(status, attempt);
        }
        catch
        {

        }
    }

    public void Dispose()
    {
        if (_lifetime.IsCancellationRequested) return;
        _lifetime.Cancel();
        try { _retrySignal.Cancel(); } catch { }
        try { _socket?.Abort(); } catch { }
        _pendingCallSignals.Clear();
        _sendLock.Dispose();
        _lifetime.Dispose();
    }
}
