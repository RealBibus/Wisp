using System.Text.Json;
using Avalonia.Threading;
using GoPing.Models;

namespace GoPing.Services;

public enum CallStatus
{
    Idle,
    Incoming,
    Outgoing,
    Active,
    Ended,
    Busy
}

public sealed record CallInfo(string CallId, string ChatId, string PeerUserId, string PeerName);

public enum ScreenShareKind { Monitor, Window }

public sealed record ScreenShareSource(ScreenShareKind Kind, string Name, nint Handle,
    int Left, int Top, int Width, int Height);

public sealed record CallStatsSnapshot(
    int? RttMs,
    double? JitterMs,
    int? PacketsLost,
    int? PacketsReceived,
    string? Codec,
    IReadOnlyList<CallJitterPoint> History);

public sealed record CallJitterPoint(long T, double Jitter, int? Rtt);

/// <summary>A minimal cross-platform bridge over the native WebView call engine.</summary>
public interface ICallWebView
{
    event Action<string>? WebMessageReceived;
    event Action? NavigationCompleted;
    Task<string?> InvokeScriptAsync(string script);
    void Navigate(Uri uri);
}

/// <summary>
/// 1:1 calls via the native WebView WebRTC engine (Assets/call). Signaling uses
/// the existing WebSocket. The UI keeps its own mic/screen permission prompts.
/// </summary>
public sealed class CallService : IDisposable
{
    private readonly ApiClient _api;
    private readonly Func<string, Task> _sendAsync;
    private readonly Action<string> _dropPending;
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);
    private readonly object _lock = new();

    private ICallWebView? _webView;
    private LoopbackAssetServer? _callAssetServer;
    private CancellationTokenSource? _screenCaptureCts;
    private Task? _screenCaptureTask;
    private Task? _initTask;
    private bool _coreReady;
    private bool _navigationCompleted;
    private TaskCompletionSource<bool>? _navigationReady;
    private string _iceServersJson = "{\"iceServers\":[{\"urls\":\"stun:stun.l.google.com:19302\"}]}";

    private CallStatus _state = CallStatus.Idle;
    private CallInfo? _current;
    private bool _muted;
    private bool _deafened;
    private bool _localSignalsReady;
    private readonly Queue<(string kind, JsonElement data)> _pendingRemoteSignals = new();
    private CancellationTokenSource? _noAnswerCts;

    public CallService(ApiClient api, Func<string, Task> sendAsync, Action<string>? dropPending = null)
    {
        _api = api;
        _sendAsync = sendAsync;
        _dropPending = dropPending ?? (_ => { });
    }

    public CallInfo? Current => _current;
    public bool IsMuted => _muted;
    public bool IsDeafened => _deafened;
    public bool IsScreenSharing { get; private set; }
    public int ScreenShareFps { get; set; } = 30;
    public string ScreenCaptureMode { get; set; } = "Auto";
    public string ScreenShareQuality { get; set; } = "HD";

    public static (int MaxWidth, long JpegQuality) ResolveScreenShareQuality(string? quality)
        => (quality ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "standard" or "sd" or "960p" => (960, 45L),
            "high" => (1280, 65L),
            "hd" or "1600p" => (1600, 75L),
            "fullhd" or "1080p" or "fhd" => (1920, 80L),
            "native" or "source" or "original" => (3840, 82L),
            _ => (1600, 75L)
        };

    public event Action<CallInfo>? Incoming;
    public event Action<CallStatus, string>? StateChanged;
    public event Action<bool, bool>? SpeakingChanged;
    public event Action? RemoteVideoCleared;
    public event Action<CallStatsSnapshot>? StatsUpdated;
    public event Action<bool, string?>? ScreenShareStateChanged;
    public event Action<bool, bool>? PeerMediaStateChanged;
    public event Action<string>? Busy;

    public Task InitializeAsync(ICallWebView? webView = null)
    {
        if (webView is not null)
        {
            if (_webView is not null)
            {
                _webView.WebMessageReceived -= OnWebMessage;
                _webView.NavigationCompleted -= OnWebViewNavigationCompleted;
            }
            _webView = webView;
            _navigationReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _webView.NavigationCompleted += OnWebViewNavigationCompleted;
            _webView.WebMessageReceived += OnWebMessage;

            // The WebView is created on the first call to keep startup light. If the
            // first initialization was deferred, run the engine setup again now.
            if (_initTask is not null && _initTask.IsCompleted && !_coreReady)
                _initTask = null;
        }
        return _initTask ??= InitializeCoreAsync();
    }

    private void OnWebViewNavigationCompleted()
    {
        _navigationCompleted = true;
        _navigationReady?.TrySetResult(true);
        CallLogger.Info("call WebView navigation completed");
    }

    private async Task InitializeCoreAsync()
    {
        try
        {
            RtcConfigResponse config = await _api.GetRtcConfigAsync();
            if (config.IceServers is { Count: > 0 })
                _iceServersJson = JsonSerializer.Serialize(new { iceServers = config.IceServers }, _jsonOptions);
            else
                _iceServersJson = DefaultIceJson();
            CallLogger.Info("ICE config loaded: " + _iceServersJson);
        }
        catch (Exception ex)
        {
            _iceServersJson = DefaultIceJson();
            CallLogger.Error("ICE config fetch failed, using STUN fallback", ex);
        }

        if (_webView is null)
        {
            CallLogger.Info("CallService WebView not attached; call engine deferred.");
            return;
        }

        await RunOnUiAsync(async () =>
        {
            try
            {
                string callHtml = Path.Combine(AppContext.BaseDirectory, "Assets", "call", "call.html");
                if (File.Exists(callHtml))
                {
                    // Serve over loopback so WebView2 treats the page as a secure context.
                    // file:// origins cannot be pre-granted via SetPermissionStateAsync,
                    // which is why the browser kept showing its own mic prompt.
                    _callAssetServer ??= new LoopbackAssetServer(
                        Path.Combine(AppContext.BaseDirectory, "Assets"));
                    await _callAssetServer.StartAsync();

                    _navigationReady ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _webView!.Navigate(new Uri(_callAssetServer.BaseUri, "call/call.html"));
                    CallLogger.Info($"call page origin: {_callAssetServer.BaseUri}");
                    Task<bool> navTask = _navigationReady.Task;
                    Task completed = await Task.WhenAny(navTask, Task.Delay(TimeSpan.FromSeconds(15)));
                    if (completed != navTask && !_navigationCompleted)
                    {
                        _coreReady = false;
                        CallLogger.Error("call.html navigation timeout");
                        return;
                    }

                    _coreReady = _navigationCompleted || await navTask;
                    if (_coreReady)
                    {
                        // Give the page a short moment to finish inline script evaluation.
                        await Task.Delay(150);
                    }
                }
                else
                {
                    CallLogger.Error($"call.html not found at {callHtml}");
                }
            }
            catch (Exception ex)
            {
                _coreReady = false;
                CallLogger.Error("WebView call engine init failed", ex);
            }
        });
    }

    private static string DefaultIceJson() =>
        "{\"iceServers\":[{\"urls\":[\"stun:stun.l.google.com:19302\",\"stun:stun1.l.google.com:19302\"]}]}";

    private void OnWebMessage(string body)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            string channel = root.TryGetProperty("channel", out var c) ? c.GetString() ?? "" : "";
            string value = root.TryGetProperty("value", out var v) ? v.ToString() : string.Empty;
            switch (channel)
            {
                case "status": OnBridgeStatus(value); break;
                case "signal": OnBridgeSignal(value); break;
                case "speaking": OnBridgeSpeaking(value); break;
                case "stats": OnBridgeStats(value); break;
                case "screenState": OnBridgeScreenState(value); break;
            }
        }
        catch (Exception ex)
        {
            CallLogger.Error("bridge message parse failed", ex);
        }
    }

    private static void RunOnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    private static Task RunOnUiAsync(Func<Task> action)
        => Dispatcher.UIThread.CheckAccess() ? action() : Dispatcher.UIThread.InvokeAsync(action);

    private async Task SendAsync(object payload)
    {
        string json = JsonSerializer.Serialize(payload, _jsonOptions);
        string type = "unknown";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("type", out var t)) type = t.GetString() ?? type;
        }
        catch { }
        CallLogger.Info($"send {type} callId={_current?.CallId}");
        await _sendAsync(json);
    }

    private void Emit(CallStatus status, string text)
    {
        _state = status;
        CallLogger.Info($"state={status} text='{text}' callId={_current?.CallId}");
        RunOnUi(() => StateChanged?.Invoke(status, text));
    }

    private Task ExecJsAsync(string script)
        => _webView?.InvokeScriptAsync(script) ?? Task.CompletedTask;

    private async Task<string?> ExecJsResultAsync(string script)
        => _webView is null ? null : await _webView.InvokeScriptAsync(script);

    private Task PostWebMessageAsync(object payload)
    {
        string json = JsonSerializer.Serialize(payload, _jsonOptions);
        return ExecJsAsync(
            $"window.dispatchEvent(new MessageEvent('message',{{data:{json}}}))");
    }

    private static string JsStr(string s) => JsonSerializer.Serialize(s);
    private static string NormalizeCallId(string? s) => (s ?? string.Empty).Replace("-", string.Empty);
    private static bool SameCall(string? a, string? b)
        => string.Equals(NormalizeCallId(a), NormalizeCallId(b), StringComparison.OrdinalIgnoreCase);

    private async Task EnsureEngineReadyAsync()
    {
        await InitializeAsync();
        if (_navigationReady is not null && !_navigationCompleted)
        {
            Task completed = await Task.WhenAny(_navigationReady.Task, Task.Delay(TimeSpan.FromSeconds(15)));
            if (completed != _navigationReady.Task && !_navigationCompleted)
                CallLogger.Error("Call engine navigation wait timed out");
        }
        for (int i = 0; i < 120 && !_coreReady; i++)
        {
            if (_navigationCompleted) _coreReady = true;
            await Task.Delay(50);
        }
        if (!_coreReady) throw new InvalidOperationException("Call engine unavailable.");
    }

    public async Task StartOutgoingAsync(string chatId, string peerUserId, string peerName)
    {
        await EnsureEngineReadyAsync();
        var call = new CallInfo(Guid.NewGuid().ToString("N"), chatId, peerUserId, peerName);
        lock (_lock)
        {
            _current = call;
            _muted = false;
            _deafened = false;
            _localSignalsReady = false;
            _pendingRemoteSignals.Clear();
        }
        IsScreenSharing = false;
        Emit(CallStatus.Outgoing, "Calling…");

        await SendAsync(new { type = "call.invite", chatId, callId = call.CallId, video = false });
        StartNoAnswerTimer(call.CallId);

        try
        {
            await ExecJsAsync($"window.gopingCall && window.gopingCall.prepare(true,{JsStr(_iceServersJson)})");
            await ExecJsAsync("window.gopingCall && window.gopingCall.startOutgoing()");
            lock (_lock)
            {
                if (SameCall(_current?.CallId, call.CallId)) _localSignalsReady = true;
            }
            await DrainPendingSignalsAsync();
            await SendMediaStateAsync();
        }
        catch (Exception ex)
        {
            CallLogger.Error("outgoing call engine failed", ex);
            if (SameCall(_current?.CallId, call.CallId)) await EndAsync("engine-error");
        }
    }

    private void StartNoAnswerTimer(string callId)
    {
        CancelNoAnswerTimer();
        var cts = new CancellationTokenSource();
        _noAnswerCts = cts;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(60), cts.Token); }
            catch (OperationCanceledException) { return; }
            CallLogger.Info($"no answer timeout callId={callId}");
            RunOnUi(() =>
            {
                if (SameCall(_current?.CallId, callId)) _ = EndAsync("no-answer");
            });
        });
    }

    private void CancelNoAnswerTimer()
    {
        try { _noAnswerCts?.Cancel(); } catch { }
        _noAnswerCts?.Dispose();
        _noAnswerCts = null;
    }

    public async Task AcceptIncomingAsync()
    {
        CallInfo? call;
        lock (_lock) call = _current;
        if (call is null) return;
        await EnsureEngineReadyAsync();
        lock (_lock) { _localSignalsReady = true; }
        Emit(CallStatus.Active, "Connecting…");
        await ExecJsAsync($"window.gopingCall && window.gopingCall.prepare(false,{JsStr(_iceServersJson)})");
        await ExecJsAsync("window.gopingCall && window.gopingCall.startIncoming()");
        await SendAsync(new { type = "call.accept", callId = call.CallId, chatId = call.ChatId });
        await DrainPendingSignalsAsync();
        await SendMediaStateAsync();
    }

    public async Task RejectIncomingAsync()
    {
        CallInfo? call;
        lock (_lock) call = _current;
        if (call is null) return;
        await SendAsync(new { type = "call.reject", callId = call.CallId, chatId = call.ChatId });
        Finish("Declined", call.CallId);
    }

    public async Task EndAsync(string reason = "hangup")
    {
        CallInfo? call;
        lock (_lock) call = _current;
        if (call is null) return;
        await SendAsync(new { type = "call.end", callId = call.CallId, chatId = call.ChatId, reason });
        Finish(reason == "no-answer" ? "No answer" : "Call ended", call.CallId);
    }

    public Task HandleInviteAsync(string callId, string chatId, string fromUserId, string peerName)
    {
        lock (_lock)
        {
            if (_current is not null)
            {
                CallLogger.Info($"busy, rejecting incoming call {callId}");
                _ = SendAsync(new { type = "call.reject", callId, chatId });
                RunOnUi(() => Busy?.Invoke($"Missed call from {peerName} — you are on another call."));
                return Task.CompletedTask;
            }
            CancelNoAnswerTimer();
            _current = new CallInfo(callId, chatId, fromUserId, peerName);
            _localSignalsReady = false;
            _pendingRemoteSignals.Clear();
            _muted = false;
            _deafened = false;
            IsScreenSharing = false;
        }
        Emit(CallStatus.Incoming, "Incoming call");
        CallInfo current = _current!;
        RunOnUi(() => Incoming?.Invoke(current));
        return Task.CompletedTask;
    }

    public async Task HandleAcceptedAsync(string callId)
    {
        CallInfo? call;
        lock (_lock) call = _current;
        if (call is null || !SameCall(call.CallId, callId)) return;
        CancelNoAnswerTimer();
        Emit(CallStatus.Active, "Connecting…");
        await DrainPendingSignalsAsync();
        await SendMediaStateAsync();
    }

    public Task HandleRejectedAsync(string callId)
    {
        Finish("Call declined", callId);
        return Task.CompletedTask;
    }

    public Task HandleEndedAsync(string callId)
    {
        Finish("Call ended", callId);
        return Task.CompletedTask;
    }

    public async Task HandleSignalAsync(string callId, string kind, JsonElement data)
    {
        CallInfo? call;
        bool ready;
        lock (_lock) { call = _current; ready = _localSignalsReady; }
        if (call is null || !SameCall(call.CallId, callId)) return;

        if (string.Equals(kind, "media-state", StringComparison.OrdinalIgnoreCase))
        {
            bool peerMuted = data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("muted", out var m) && m.GetBoolean();
            bool peerDeafened = data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("deafened", out var d) && d.GetBoolean();
            RunOnUi(() => PeerMediaStateChanged?.Invoke(peerMuted, peerDeafened));
            return;
        }

        if (!ready)
        {
            lock (_lock) _pendingRemoteSignals.Enqueue((kind, data.Clone()));
            CallLogger.Info($"buffered remote signal kind={kind} callId={callId}");
            return;
        }
        await ForwardSignalToEngineAsync(kind, data);
    }

    private async Task DrainPendingSignalsAsync()
    {
        List<(string kind, JsonElement data)> items;
        lock (_lock)
        {
            items = _pendingRemoteSignals.ToList();
            _pendingRemoteSignals.Clear();
        }
        foreach ((string kind, JsonElement data) in items)
            await ForwardSignalToEngineAsync(kind, data);
    }

    private async Task ForwardSignalToEngineAsync(string kind, JsonElement data)
    {
        try
        {
            var msg = JsonSerializer.Serialize(new { kind, data }, _jsonOptions);
            CallLogger.Info($"forward signal kind={kind} callId={_current?.CallId}");
            await ExecJsAsync($"window.gopingCall && window.gopingCall.handleSignal({JsStr(msg)})");
        }
        catch (Exception ex)
        {
            CallLogger.Error($"forward signal failed kind={kind}", ex);
        }
    }

    public Task HandlePeerRejoinedAsync()
    {
        CallInfo? call;
        lock (_lock) call = _current;
        return call is not null && _state == CallStatus.Active
            ? ExecJsAsync("window.gopingCall && window.gopingCall.reconnect()")
            : Task.CompletedTask;
    }

    public Task OnRealtimeReconnectedAsync()
    {
        CallInfo? call;
        lock (_lock) call = _current;
        return call is null ? Task.CompletedTask : SendAsync(new
        {
            type = "call.rejoin",
            callId = call.CallId,
            chatId = call.ChatId
        });
    }

    public Task SetMutedAsync(bool muted)
    {
        _muted = muted;
        _ = SendMediaStateAsync();
        return ExecJsAsync($"window.gopingCall && window.gopingCall.setMuted({(muted ? "true" : "false")})");
    }

    public Task SetDeafenedAsync(bool deafened)
    {
        _deafened = deafened;
        _ = SendMediaStateAsync();
        return ExecJsAsync($"window.gopingCall && window.gopingCall.setDeafened({(deafened ? "true" : "false")})");
    }

    public Task SetRemoteVolumeAsync(double volume)
    {
        double v = Math.Clamp(volume, 0.0, 4.0);
        return ExecJsAsync(
            $"window.gopingCall && window.gopingCall.setRemoteVolume({v.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
    }

    private Task SendMediaStateAsync()
    {
        CallInfo? call;
        lock (_lock) call = _current;
        if (call is null) return Task.CompletedTask;
        return SendAsync(new
        {
            type = "call.signal",
            callId = call.CallId,
            chatId = call.ChatId,
            kind = "media-state",
            data = new { muted = _muted, deafened = _deafened }
        });
    }

    public async Task StartScreenShareAsync(ScreenShareSource source)
    {
        CallInfo? current;
        lock (_lock) current = _current;
        if (current is null) throw new InvalidOperationException("No active call.");
        await EnsureEngineReadyAsync();

        // Wait until the peer connection exists; otherwise the JS engine throws
        // "No active call" and the share never starts.
        bool pcReady = false;
        for (int i = 0; i < 30; i++)
        {
            string? result = await ExecJsResultAsync(
                "window.gopingCall && window.gopingCall.hasActivePc ? window.gopingCall.hasActivePc() : false");
            if (string.Equals(result, "true", StringComparison.OrdinalIgnoreCase)) { pcReady = true; break; }
            await Task.Delay(100);
        }
        if (!pcReady) throw new InvalidOperationException("Call connection is not ready yet. Try again in a moment.");

        await StopScreenCaptureLoopAsync(stopJs: false);

        (int maxWidth, long jpegQuality) = ResolveScreenShareQuality(ScreenShareQuality);
        int width = Math.Clamp(source.Width, 320, maxWidth);
        int height = Math.Clamp(source.Height, 180, 4000);
        int fps = Math.Clamp(ScreenShareFps, 10, 60);

        CallLogger.Info($"Starting external screen share: {source.Kind} {source.Name} {width}x{height} @{fps} mode={ScreenCaptureMode}");
        await ExecJsAsync($"window.gopingCall && window.gopingCall.startScreenShareExternal({width},{height},{fps})");

        _screenCaptureCts = new CancellationTokenSource();
        _screenCaptureTask = Task.Run(() => ScreenCaptureLoopAsync(source, maxWidth, jpegQuality, fps, _screenCaptureCts.Token));
        IsScreenSharing = true;
        CallLogger.Info("Screen sharing started via external frames (no browser picker).");
    }

    private async Task ScreenCaptureLoopAsync(ScreenShareSource source, int maxWidth, long quality, int fps, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Screen capture is supported on Windows only.");

        int interval = Math.Max(16, 1000 / Math.Max(1, fps));
        try
        {
            while (!token.IsCancellationRequested)
            {
                string? dataUrl = ScreenCaptureService.CaptureDataUrl(source, maxWidth, quality);
                if (dataUrl is not null)
                {
                    // WebView2 COM objects are apartment-threaded: every script call
                    // must happen on the UI thread that created the controller.
                    await RunOnUiAsync(() => PostWebMessageAsync(new { type = "screenFrame", dataUrl }));
                }
                await Task.Delay(interval, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            CallLogger.Error("Screen capture loop failed", ex);
            RunOnUi(() => ScreenShareStateChanged?.Invoke(false, ex.Message));
        }
    }

    private async Task StopScreenCaptureLoopAsync(bool stopJs)
    {
        _screenCaptureCts?.Cancel();
        if (_screenCaptureTask is not null)
        {
            try { await _screenCaptureTask.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch { }
        }
        _screenCaptureTask = null;
        _screenCaptureCts?.Dispose();
        _screenCaptureCts = null;

        if (stopJs)
        {
            await ExecJsAsync("window.gopingCall && window.gopingCall.stopScreenShare().catch(e=>console.error(e))");
        }
    }

    public async Task StopScreenShareAsync()
    {
        await StopScreenCaptureLoopAsync(stopJs: true);
        IsScreenSharing = false;
    }

    private void Finish(string text, string? callId)
    {
        CancelNoAnswerTimer();
        CallInfo? call;
        lock (_lock) call = _current;
        if (callId is not null && call is not null && !SameCall(call.CallId, callId)) return;
        lock (_lock)
        {
            _current = null;
            _localSignalsReady = false;
            _pendingRemoteSignals.Clear();
        }
        IsScreenSharing = false;
        _ = StopScreenCaptureLoopAsync(stopJs: false);
        _ = ExecJsAsync("window.gopingCall && window.gopingCall.stop()");
        Emit(CallStatus.Ended, text);
        RunOnUi(() => RemoteVideoCleared?.Invoke());
    }

    internal void OnBridgeStatus(string text)
    {
        CallLogger.Info($"bridge status: {text} callId={_current?.CallId}");
        lock (_lock)
        {
            if (_current is null) return;
        }
        if (string.Equals(text, "Connected", StringComparison.OrdinalIgnoreCase))
            Emit(CallStatus.Active, "Connected");
        else if (string.Equals(text, "Screen sharing", StringComparison.OrdinalIgnoreCase))
            Emit(CallStatus.Active, "Screen sharing");
        else if (text.StartsWith("Reconnecting", StringComparison.OrdinalIgnoreCase))
            Emit(CallStatus.Active, "Reconnecting…");
        else if (string.Equals(text, "Ended", StringComparison.OrdinalIgnoreCase))
        { }
        else if (_state is CallStatus.Active or CallStatus.Outgoing)
            Emit(_state, text);
    }

    internal void OnBridgeSignal(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            string kind = root.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "";
            JsonElement data = root.TryGetProperty("data", out var d) ? d.Clone() : default;
            CallInfo? call;
            lock (_lock) call = _current;
            if (call is null) return;

            if (string.Equals(kind, "screen-stop", StringComparison.OrdinalIgnoreCase))
            {
                IsScreenSharing = false;
                RunOnUi(() => RemoteVideoCleared?.Invoke());
            }
            object payload = new
            {
                type = "call.signal",
                callId = call.CallId,
                chatId = call.ChatId,
                kind,
                data
            };
            _ = SendAsync(payload);
        }
        catch (Exception ex)
        {
            CallLogger.Error("bridge signal parse failed", ex);
        }
    }

    internal void OnBridgeSpeaking(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            bool local = doc.RootElement.TryGetProperty("local", out var l) && l.GetBoolean();
            bool remote = doc.RootElement.TryGetProperty("remote", out var r) && r.GetBoolean();
            RunOnUi(() => SpeakingChanged?.Invoke(local, remote));
        }
        catch { }
    }

    internal void OnBridgeStats(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            int? rtt = root.TryGetProperty("rttMs", out var rttEl) && rttEl.ValueKind == JsonValueKind.Number
                ? rttEl.GetInt32() : null;
            double? jitter = root.TryGetProperty("jitterMs", out var jEl) && jEl.ValueKind == JsonValueKind.Number
                ? jEl.GetDouble() : null;
            int? lost = root.TryGetProperty("packetsLost", out var plEl) && plEl.ValueKind == JsonValueKind.Number
                ? plEl.GetInt32() : null;
            int? recv = root.TryGetProperty("packetsReceived", out var prEl) && prEl.ValueKind == JsonValueKind.Number
                ? prEl.GetInt32() : null;
            string? codec = root.TryGetProperty("codec", out var cEl) && cEl.ValueKind == JsonValueKind.String
                ? cEl.GetString() : null;

            var history = new List<CallJitterPoint>();
            if (root.TryGetProperty("history", out var hEl) && hEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in hEl.EnumerateArray())
                {
                    long t = item.TryGetProperty("t", out var tEl) && tEl.ValueKind == JsonValueKind.Number
                        ? tEl.GetInt64() : 0;
                    double j = item.TryGetProperty("jitter", out var hjEl) && hjEl.ValueKind == JsonValueKind.Number
                        ? hjEl.GetDouble() : 0;
                    int? hr = item.TryGetProperty("rtt", out var hrEl) && hrEl.ValueKind == JsonValueKind.Number
                        ? hrEl.GetInt32() : null;
                    history.Add(new CallJitterPoint(t, j, hr));
                }
            }
            var snap = new CallStatsSnapshot(rtt, jitter, lost, recv, codec, history);
            RunOnUi(() => StatsUpdated?.Invoke(snap));
        }
        catch (Exception ex)
        {
            CallLogger.Error("bridge stats parse failed", ex);
        }
    }

    internal void OnBridgeScreenState(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            bool sharing = root.TryGetProperty("sharing", out var sEl) && sEl.GetBoolean();
            string? error = root.TryGetProperty("error", out var eEl) && eEl.ValueKind == JsonValueKind.String
                ? eEl.GetString() : null;
            IsScreenSharing = sharing;
            CallLogger.Info($"bridge screenState sharing={sharing} error={error}");
            RunOnUi(() => ScreenShareStateChanged?.Invoke(sharing, error));
        }
        catch (Exception ex)
        {
            CallLogger.Error("bridge screenState parse failed", ex);
        }
    }

    public void Dispose()
    {
        _ = StopScreenCaptureLoopAsync(stopJs: false);
        _callAssetServer?.Dispose();
        _callAssetServer = null;
    }
}
