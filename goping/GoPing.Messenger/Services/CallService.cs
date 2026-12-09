using System.Runtime.InteropServices;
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
    Busy,
    /// <summary>Абонент не ответил за отведённые гудки: оверлей остаётся
    /// открытым на несколько секунд, чтобы показать ошибку с цитатой.</summary>
    NoAnswer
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
    private NativeScreenShareService? _nativeShare;
    private Task? _initTask;
    private bool _coreReady;
    private bool _navigationCompleted;
    private TaskCompletionSource<bool>? _navigationReady;
    private string _iceServersJson = "{\"iceServers\":[{\"urls\":\"stun:stun.l.google.com:19302\"}]}";

    private CallStatus _state = CallStatus.Idle;
    private CallInfo? _current;
    private ScreenShareSource? _currentShareSource;
    private bool _muted;
    private bool _deafened;
    private bool _localSignalsReady;
    private readonly Queue<(string kind, JsonElement data)> _pendingRemoteSignals = new();
    /// <summary>Инвайты, уже показанные пользователю: защита от повторной доставки.</summary>
    private readonly HashSet<string> _seenInvites = new();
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
    public int ScreenShareFps { get; set; } = 60;
    public string ScreenCaptureMode { get; set; } = "Auto";
    public string ScreenShareQuality { get; set; } = "HD";
    /// <summary>Draw the mouse cursor into shared frames (DXGI duplication
    /// does not composite it). Default on, like Discord.</summary>
    public bool ScreenShareShowCursor { get; set; } = true;

    /// <summary>Max capture width for a screen-share quality preset.</summary>
    public static int ResolveScreenShareQuality(string? quality)
        => (quality ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "720p" or "hd" or "standard" or "sd" or "960p" => 1280,
            "1440p" or "qhd" => 2560,
            "4k" or "uhd" or "2160p" => 3840,
            _ => 1920
        };

    public event Action<CallInfo>? Incoming;
    public event Action<CallStatus, string>? StateChanged;
    public event Action<bool, bool>? SpeakingChanged;
    public event Action? RemoteVideoCleared;
    public event Action<CallStatsSnapshot>? StatsUpdated;
    public event Action<bool, string?>? ScreenShareStateChanged;
    /// <summary>The call page asked for a screen share (native picker on the host).</summary>
    public event Action? ScreenShareRequested;
    public event Action<bool, bool>? PeerMediaStateChanged;
    public event Action<string>? Busy;
    /// <summary>Raw BGRA frame decoded from the peer's native WebRTC screen share (viewer side).</summary>
    public event Action<byte[], int, int, int>? RawScreenFrameReceived;
    /// <summary>Raw BGRA frame of our own screen (local preview while sharing).</summary>
    public event Action<byte[], int, int, int>? LocalScreenFrameReceived;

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
                case "screen-request":
                    CallLogger.Info("bridge screen-request (native picker)");
                    RunOnUi(() => ScreenShareRequested?.Invoke());
                    break;
                case "log":
                    // Engine diagnostics (mic state, watchdogs, JS errors).
                    CallLogger.Info("engine: " + value);
                    break;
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
        // Ring the peer right away; the WebView engine (which can take seconds on
        // a cold start) is initialized while the callee's phone is ringing.
        await SendAsync(new { type = "call.invite", chatId, callId = call.CallId, video = false });
        StartNoAnswerTimer(call.CallId);

        try
        {
            await EnsureEngineReadyAsync();
            await ExecJsAsync($"window.gopingCall && window.gopingCall.prepare(true,{JsStr(_iceServersJson)})");
            await ExecJsAsync("window.gopingCall && window.gopingCall.startOutgoing()");
            string? enginePresent = await ExecJsResultAsync("window.gopingCall ? '1' : '0'");
            // ExecuteScriptAsync returns a JSON-encoded value, so '1' arrives quoted.
            if (string.IsNullOrWhiteSpace(enginePresent) || !enginePresent.Contains('1'))
                CallLogger.Error("call engine bridge missing (window.gopingCall is undefined)");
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

    /// <summary>Сколько секунд гудков ждём ответа, прежде чем сбросить звонок.</summary>
    private static readonly TimeSpan NoAnswerTimeout = TimeSpan.FromMinutes(2);

    /// <summary>Real quotes (no em dashes) for the "no answer" error.</summary>
    private static readonly string[] NoAnswerQuotes =
    [
        "“Time and money are largely interchangeable.”\nWinston Churchill",
        "“Time is the most valuable thing a man can spend.”\nTheophrastus",
        "“Ordinary people merely think how they shall spend their time; a man of talent tries to use it.”\nArthur Schopenhauer",
        "“Nothing is a waste of time if you use the experience wisely.”\nAuguste Rodin",
        "“Patience is bitter, but its fruit is sweet.”\nJean-Jacques Rousseau",
        "“Silence is one of the great arts of conversation.”\nMarcus Tullius Cicero",
    ];

    private static string NoAnswerText()
    {
        string quote = NoAnswerQuotes[Random.Shared.Next(NoAnswerQuotes.Length)];
        return $"Don't waste your money, nobody is picking up.\n{quote}";
    }

    private void StartNoAnswerTimer(string callId)
    {
        CancelNoAnswerTimer();
        var cts = new CancellationTokenSource();
        _noAnswerCts = cts;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(NoAnswerTimeout, cts.Token); }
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
        // Accept and switch the UI immediately: WebView engine init can take
        // seconds, and the caller must not wait for it to see the accept.
        lock (_lock) { _localSignalsReady = true; }
        Emit(CallStatus.Active, "Connecting…");
        await SendAsync(new { type = "call.accept", callId = call.CallId, chatId = call.ChatId });
        try
        {
            await EnsureEngineReadyAsync();
            await ExecJsAsync($"window.gopingCall && window.gopingCall.prepare(false,{JsStr(_iceServersJson)})");
            await ExecJsAsync("window.gopingCall && window.gopingCall.startIncoming()");
            string? enginePresent = await ExecJsResultAsync("window.gopingCall ? '1' : '0'");
            // ExecuteScriptAsync returns a JSON-encoded value, so '1' arrives quoted.
            if (string.IsNullOrWhiteSpace(enginePresent) || !enginePresent.Contains('1'))
                CallLogger.Error("call engine bridge missing (window.gopingCall is undefined)");
            await DrainPendingSignalsAsync();
            await SendMediaStateAsync();
        }
        catch (Exception ex)
        {
            CallLogger.Error("incoming call engine failed", ex);
            if (SameCall(_current?.CallId, call.CallId)) await EndAsync("engine-error");
        }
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
        Finish(reason == "no-answer" ? NoAnswerText() : "Call ended", call.CallId,
            reason == "no-answer" ? CallStatus.NoAnswer : CallStatus.Ended);
    }

    public Task HandleInviteAsync(string callId, string chatId, string fromUserId, string peerName)
    {
        lock (_lock)
        {
            // Один и тот же инвайт показываем только один раз: повторная
            // доставка (переподключение WS, гонки сервера) не должна снова
            // открывать карточку звонка, которую пользователь уже закрыл.
            if (!_seenInvites.Add(callId))
            {
                CallLogger.Info($"duplicate invite ignored callId={callId}");
                return Task.CompletedTask;
            }
            if (_seenInvites.Count > 64)
            {
                _seenInvites.Remove(_seenInvites.First());
            }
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
        // Warm up the WebView engine now so Accept is instant when the user clicks it.
        _ = Task.Run(async () =>
        {
            try { await EnsureEngineReadyAsync(); }
            catch { /* Accept will report the failure if the engine never becomes ready. */ }
        });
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

    /// <summary>reason="no-answer" — сервер снял гудки по таймауту дозвона.</summary>
    public Task HandleEndedAsync(string callId, string? reason = null)
    {
        if (string.Equals(reason, "no-answer", StringComparison.Ordinal))
            Finish(NoAnswerText(), callId, CallStatus.NoAnswer);
        else
            Finish("Call ended", callId);
        return Task.CompletedTask;
    }

    /// <summary>Абонент сейчас офлайн: звонок не рвём — гудки продолжаются,
    /// сервер доставит инвайт, когда он появится, а через 2 минуты пришлёт
    /// no-answer с ошибкой. Оставлено для совместимости со старым сервером.</summary>
    public void HandleUnavailableAsync(string callId)
        => CallLogger.Info($"peer unavailable, keep ringing callId={callId}");

    public async Task HandleSignalAsync(string callId, string kind, JsonElement data)
    {
        CallInfo? call;
        bool ready;
        lock (_lock) { call = _current; ready = _localSignalsReady; }
        if (call is null || !SameCall(call.CallId, callId))
        {
            CallLogger.Info($"signal dropped: current={(call?.CallId ?? "null")} got={callId} same={call is not null && SameCall(call.CallId, callId)} kind={kind}");
            return;
        }

        if (kind.StartsWith("ss-", StringComparison.Ordinal))
        {
            // Native screen-share PC signaling — never touches the page engine.
            // The service must also exist on the viewer side: it is created here
            // on the first ss-* signal if this client never shared in this call.
            NativeScreenShareService native = EnsureNativeShare();
            await native.HandleSignalAsync(kind, data);
            return;
        }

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

        await StopScreenCaptureLoopAsync(notifyPeer: false);

        int maxWidth = ResolveScreenShareQuality(ScreenShareQuality);
        // Real downscale: the capture loop scales frames to width x height before
        // encoding (even dimensions — YUV420 needs them).
        int width = Math.Clamp(source.Width, 320, maxWidth) & ~1;
        int height = Math.Max(2, (int)((long)source.Height * width / source.Width) & ~1);
        int fps = Math.Clamp(ScreenShareFps, 10, 120);

        _currentShareSource = source;

        // Native path only: DXGI frames → VP8 → real WebRTC video track, the way
        // Discord/Telegram stream screens. There is no fallback: on failure the
        // share stops and the error surfaces to the caller.
        await StartNativeShareAsync(source, width, height, fps);
        IsScreenSharing = true;
        // The page engine is not involved in the native share, so its bridge
        // never reports screenState — raise the UI event here.
        RunOnUi(() => ScreenShareStateChanged?.Invoke(true, null));
        CallLogger.Info($"Screen sharing started via native WebRTC video track ({width}x{height} @{fps}).");
    }

    private NativeScreenShareService EnsureNativeShare()
    {
        if (_nativeShare is not null) return _nativeShare;
        _nativeShare = new NativeScreenShareService((kind, data) => SendCallSignalAsync(kind, data))
        {
            IceServersJson = _iceServersJson
        };
        _nativeShare.FrameDecoded += (pixels, w, h, stride) => RunOnUi(() => RawScreenFrameReceived?.Invoke(pixels, w, h, stride));
        _nativeShare.StateChanged += error => OnNativeShareFailed(error);
        return _nativeShare;
    }

    /// <summary>Starts the native H264/WebRTC share. Throws on failure.
    /// Both whole monitors and individual windows are supported: a window is
    /// captured by cropping the containing monitor's duplication output to the
    /// window's current bounds (re-read every frame, so moving it keeps sharing).</summary>
    private async Task StartNativeShareAsync(ScreenShareSource source, int width, int height, int fps)    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Screen sharing is Windows-only.");
        try
        {
            NativeScreenShareService native = EnsureNativeShare();
            native.Fps = fps;
            // ~5 Mbps at 1080p30, scaled with resolution; VP8 needs enough headroom
            // or motion turns into a slideshow.
            // Desktop content (dark themes, gradients, text) needs far more
            // headroom than the old formula: at ~6 Mbps 1080p the encoder
            // quantizes it into grey-blue mush and visible macroblock "squares".
            native.TargetKbps = (uint)Math.Clamp((long)(width * height * fps) / 6000, 800, 12000);
            // Deliberately NOT calling startScreenShareExternal: the page engine
            // must stay out of the video path in native mode, otherwise its blank
            // canvas track would fight the real video track.
            await native.StartSharerAsync(_iceServersJson);

            CancellationTokenSource cts = new();
            _screenCaptureCts = cts;
            _screenCaptureTask = Task.Run(() => NativeShareCaptureLoopAsync(source, width, height, fps, cts.Token));
        }
        catch (Exception ex)
        {
            CallLogger.Error("native share setup failed", ex);
            _nativeShare?.Stop();
            throw new InvalidOperationException("Screen sharing failed to start: " + ex.Message, ex);
        }
    }

    private async Task NativeShareCaptureLoopAsync(ScreenShareSource source, int width, int height, int fps, CancellationToken token)
    {
        int captureInterval = Math.Max(4, 1000 / Math.Max(1, fps));
        NativeScreenShareService native = _nativeShare!;
        CallLogger.Info($"native share: capture loop started {source.Width}x{source.Height} @ {source.Left},{source.Top} hMon=0x{source.Handle:X}");

        // Capture and encode run on separate threads: VP8 encoding takes ~40ms
        // per 1080p frame and would otherwise drag the capture loop down to
        // ~14fps. The encoder always picks up the most recent captured frame.
        object gate = new();
        byte[]? latest = null;
        int latestW = 0, latestH = 0, latestStride = 0;
        byte[]? encodeBuffer = null;
        int captured = 0, empty = 0, failed = 0;

        Task encoderTask = Task.Run(async () =>
        {
            int encodeInterval = Math.Max(8, 1000 / Math.Max(1, fps));
            while (!token.IsCancellationRequested)
            {
                byte[]? frame; int w = 0, h = 0, stride = 0;
                // Copy out of the ring buffer and hand PushFrame a private
                // buffer: PushFrame holds the frame for the whole encode while
                // the capture thread moves on. The copy happens under the gate —
                // outside it the capture thread overwrote the ring slot mid-copy
                // and the encoder got a torn frame (smear / purple blocks until
                // the next keyframe).
                lock (gate)
                {
                    frame = latest; latest = null;
                    w = latestW; h = latestH; stride = latestStride;
                    if (frame is not null && w > 0)
                    {
                        if (encodeBuffer is null || encodeBuffer.Length < frame.Length)
                            encodeBuffer = new byte[frame.Length];
                        Buffer.BlockCopy(frame, 0, encodeBuffer, 0, frame.Length);
                    }
                }
                if (frame is not null && w > 0)
                    native.PushFrame(encodeBuffer, w, h, stride);
                await Task.Delay(encodeInterval, token);
            }
        }, token);

        byte[]?[] ring = new byte[3][]; // rotating capture buffers
        int ringIndex = 0;
        int lastW = 0, lastH = 0, lastStride = 0;
        DateTimeOffset lastPreviewUtc = DateTimeOffset.MinValue;
        try
        {
            while (!token.IsCancellationRequested)
            {
                // Resolve the capture rect every frame: a window can move or
                // resize, and then the containing monitor (and its duplicator)
                // changes with it. Monitor sources stay static.
                nint hMonitor;
                System.Drawing.Rectangle captureRect;
                if (source.Kind == ScreenShareKind.Window)
                {
                    if (!NativeWindow.TryGetBounds(source.Handle, out captureRect))
                    {
                        empty++;
                        await Task.Delay(captureInterval, token);
                        continue;
                    }
                    hMonitor = NativeWindow.GetContainingMonitor(source.Handle);
                }
                else
                {
                    hMonitor = source.Handle;
                    captureRect = new System.Drawing.Rectangle(source.Left, source.Top, source.Width, source.Height);
                }

                bool ok;
                System.Drawing.Bitmap? bmp = null;
                try
                {
                    ok = DesktopDuplication.TryCapture(hMonitor, captureRect, out bmp);
                }
                catch (Exception ex)
                {
                    ok = false;
                    failed++;
                    if (failed <= 3 || failed % 100 == 0)
                        CallLogger.Error("native share: capture threw", ex);
                }
                if (ok && bmp is not null)
                {
                    captured++;
                    if (captured <= 3 || captured % 300 == 0)
                        CallLogger.Info($"native share: capture #{captured} {bmp.Width}x{bmp.Height} (empty={empty} failed={failed})");
                    try
                    {
                        // DXGI duplication does not composite the cursor — draw it.
                        if (ScreenShareShowCursor)
                            CursorOverlay.Draw(bmp, captureRect);
                        var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height),
                            System.Drawing.Imaging.ImageLockMode.ReadOnly,
                            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        try
                        {
                            // Scale to the configured share resolution (quality
                            // setting): the encoder must not see the monitor's
                            // native size or the resolution option does nothing.
                            int srcW = data.Width, srcH = data.Height, srcStride = data.Stride;
                            bool scale = srcW != width || srcH != height;
                            int w = scale ? width : srcW;
                            int h = scale ? height : srcH;
                            int stride = scale ? w * 4 : srcStride;
                            if (w != lastW || h != lastH || stride != lastStride)
                            {
                                for (int i = 0; i < ring.Length; i++) ring[i] = new byte[h * stride];
                                lastW = w; lastH = h; lastStride = stride;
                            }
                            byte[] pixels = ring[ringIndex]!;
                            if (scale)
                            {
                                int sxStep = (int)(((long)srcW << 16) / w);
                                int syStep = (int)(((long)srcH << 16) / h);
                                unsafe
                                {
                                    byte* basePtr = (byte*)data.Scan0;
                                    Parallel.For(0, h, dy =>
                                    {
                                        byte* srow = basePtr + (nint)((dy * syStep) >> 16) * srcStride;
                                        int dof = dy * stride;
                                        for (int dx = 0; dx < w; dx++)
                                        {
                                            int so = ((dx * sxStep) >> 16) * 4;
                                            pixels[dof + dx * 4] = srow[so];
                                            pixels[dof + dx * 4 + 1] = srow[so + 1];
                                            pixels[dof + dx * 4 + 2] = srow[so + 2];
                                            pixels[dof + dx * 4 + 3] = 255;
                                        }
                                    });
                                }
                            }
                            else
                            {
                                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                            }
                            lock (gate)
                            {
                                latest = pixels;
                                latestW = w; latestH = h; latestStride = stride;
                            }
                            ringIndex = (ringIndex + 1) % ring.Length;
                            // Hand this complete buffer to the local preview; throttled
                            // to ~30fps to spare the UI thread.
                            DateTimeOffset now = DateTimeOffset.UtcNow;
                            if ((now - lastPreviewUtc).TotalMilliseconds >= 33)
                            {
                                lastPreviewUtc = now;
                                // Downscale for the small preview chip: blitting a
                                // full 1080p frame ~30x/s into a 224x128 chip wastes
                                // UI-thread time on every frame.
                                int targetW = Math.Min(448, w & ~1);
                                if (w > targetW)
                                {
                                    int ph2 = Math.Max(2, (int)((long)h * targetW / w) & ~1);
                                    int pstride2 = targetW * 4;
                                    byte[] preview = new byte[ph2 * pstride2];
                                    int sxStep = (int)(((long)w << 16) / targetW);
                                    int syStep = (int)(((long)h << 16) / ph2);
                                    Parallel.For(0, ph2, dy =>
                                    {
                                        int sy = (dy * syStep) >> 16;
                                        for (int dx = 0; dx < targetW; dx++)
                                        {
                                            int so = sy * stride + ((dx * sxStep) >> 16) * 4;
                                            int dof = dy * pstride2 + dx * 4;
                                            preview[dof] = pixels[so];
                                            preview[dof + 1] = pixels[so + 1];
                                            preview[dof + 2] = pixels[so + 2];
                                            preview[dof + 3] = 255;
                                        }
                                    });
                                    int pw2 = targetW;
                                    RunOnUi(() => LocalScreenFrameReceived?.Invoke(preview, pw2, ph2, pstride2));
                                }
                                else
                                {
                                    byte[] preview = pixels;
                                    int pw = w, ph = h, pstride = stride;
                                    RunOnUi(() => LocalScreenFrameReceived?.Invoke(preview, pw, ph, pstride));
                                }
                            }
                        }
                        finally
                        {
                            bmp.UnlockBits(data);
                        }
                    }
                    finally
                    {
                        bmp.Dispose();
                    }
                }
                else
                {
                    empty++;
                    if (empty == 1 || empty % 300 == 0)
                        CallLogger.Info($"native share: capture empty x{empty} (no new frame or duplication unavailable)");
                }
                await Task.Delay(captureInterval, token);
            }
        }
        finally
        {
            try { encoderTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    private async Task SendCallSignalAsync(string kind, object data)
    {
        CallInfo? call;
        lock (_lock) call = _current;
        if (call is null) throw new InvalidOperationException("No active call.");
        await SendAsync(new { type = "call.signal", callId = call.CallId, kind, data });
    }

    private void OnNativeShareFailed(string? error)
    {
        if (error is null) return;
        // Fatal native failure: tear the share down and surface the error.
        // There is no fallback path by design.
        CallLogger.Error("native share failed: " + error);
        _nativeShare?.Stop();
        IsScreenSharing = false;
        RunOnUi(() => ScreenShareStateChanged?.Invoke(false, "Screen sharing failed: " + error));
    }

    private async Task StopScreenCaptureLoopAsync(bool notifyPeer = true)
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
        if (notifyPeer) _nativeShare?.Stop();
        else _nativeShare?.CloseSilently();
    }

    public async Task StopScreenShareAsync()
    {
        await StopScreenCaptureLoopAsync();
        _currentShareSource = null;
        IsScreenSharing = false;
        RunOnUi(() => ScreenShareStateChanged?.Invoke(false, null));
    }

    /// <summary>Restarts the active share with the current settings (new FPS /
    /// resolution / bitrate): drops the session quietly — an ss-stop here would
    /// blank the viewers while a fresh ss-offer follows right away — and starts
    /// a new session for the same source.</summary>
    public async Task RestartScreenShareAsync()
    {
        ScreenShareSource? source;
        lock (_lock) source = _currentShareSource;
        if (source is null) throw new InvalidOperationException("Not sharing.");
        await StopScreenCaptureLoopAsync(notifyPeer: false);
        await StartScreenShareAsync(source);
    }

    private void Finish(string text, string? callId, CallStatus status = CallStatus.Ended)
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
        _currentShareSource = null;
        _nativeShare?.Stop();
        RunOnUi(() => ScreenShareStateChanged?.Invoke(false, null));
        _ = StopScreenCaptureLoopAsync();
        _ = ExecJsAsync("window.gopingCall && window.gopingCall.stop()");
        Emit(status, text);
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
        _ = StopScreenCaptureLoopAsync();
        _callAssetServer?.Dispose();
        _callAssetServer = null;
    }
}
