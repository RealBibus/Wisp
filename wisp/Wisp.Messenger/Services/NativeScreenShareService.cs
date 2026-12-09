using System.Diagnostics;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace Wisp.Services;








public sealed class NativeScreenShareService : IDisposable
{

    public event Action<byte[], int, int, int>? FrameDecoded;

    public event Action<string?>? StateChanged;
    public event Action<bool>? ConnectionChanged;

    private readonly Func<string, object, Task> _sendSignal;
    private RTCPeerConnection? _pc;
    private H264Encoder? _h264Encoder;
    private H264Decoder? _h264Decoder;
    private bool _isSharer;
    private bool _disposed;
    private uint _rtpTimestamp;
    private long _lastSendStopwatch;
    private DateTimeOffset _lastKeyFrameUtc = DateTimeOffset.MinValue;
    private readonly object _encodeGate = new();
    private bool _notConnectedLogged;
    private long _framesSent;



    private volatile bool _answerReceived;
    private string? _lastOfferSdp;
    private readonly Queue<string> _pendingRemoteIce = new();



    public int Fps { get; set; } = 60;


    public string IceServersJson { get; set; } = "{\"iceServers\":[{\"urls\":\"stun:stun.l.google.com:19302\"}]}";


    public uint? TargetKbps { get; set; }

    public NativeScreenShareService(Func<string, object, Task> sendSignal)
    {
        _sendSignal = sendSignal;
    }

    public bool IsConnected => _pc?.connectionState == RTCPeerConnectionState.connected;





    public async Task StartSharerAsync(string iceServersJson)
    {
        _isSharer = true;
        _answerReceived = false;
        _pc = CreatePeer(iceServersJson);
        var format = new VideoFormat(96, "H264", 90000, null);
        _pc.addTrack(new MediaStreamTrack(format, MediaStreamStatusEnum.SendOnly));
        _pc.onicecandidate += OnLocalIceCandidate;

        var offer = _pc.createOffer(null!);
        await _pc.setLocalDescription(offer);
        await _sendSignal("ss-offer", new { sdp = offer.sdp, codec = "h264" });
        CallLogger.Info("native share: offer sent (codec=h264)");
        _ = ResendOfferUntilAnsweredAsync(offer.sdp);
    }

    private async Task ResendOfferUntilAnsweredAsync(string sdp)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            await Task.Delay(2000);
            if (_answerReceived || _disposed) return;
            RTCPeerConnection? pc = _pc;
            if (pc is null || pc.connectionState == RTCPeerConnectionState.connected) return;
            try
            {
                await _sendSignal("ss-offer", new { sdp, codec = "h264" });
                CallLogger.Info($"native share: offer re-sent (attempt {attempt + 2})");
            }
            catch
            {
                return;
            }
        }
    }




    public unsafe void PushFrame(byte[] bgra, int width, int height, int stride)
    {
        RTCPeerConnection? pc = _pc;
        if (pc is null || pc.connectionState != RTCPeerConnectionState.connected || !_isSharer)
        {
            if (!_notConnectedLogged)
            {
                _notConnectedLogged = true;
                CallLogger.Info($"native share: PushFrame skipped, pc={pc is not null} state={pc?.connectionState} sharer={_isSharer}");
            }
            return;
        }
        if (!Monitor.TryEnter(_encodeGate)) return;
        try
        {

            if (_pc is null || !_isSharer) return;
            if (_h264Encoder is null)
            {
                _h264Encoder = new H264Encoder(width, height, TargetKbps ?? 6000);
                _lastSendStopwatch = 0;
            }
            if (DateTimeOffset.UtcNow - _lastKeyFrameUtc > TimeSpan.FromSeconds(1))
            {
                _h264Encoder.ForceKeyFrame();
                _lastKeyFrameUtc = DateTimeOffset.UtcNow;
            }





            long now = Stopwatch.GetTimestamp();
            if (_lastSendStopwatch != 0)
            {
                double elapsedSec = (now - _lastSendStopwatch) / (double)Stopwatch.Frequency;
                uint ticks = (uint)(elapsedSec * 90000);
                if (ticks > 0) { _rtpTimestamp += ticks; _h264Encoder.AdvancePts(ticks); }
            }
            _lastSendStopwatch = now;


            byte[] encoded = _h264Encoder.Encode(bgra, stride);
            if (encoded is null || encoded.Length == 0) return;

            _framesSent++;
            if (_framesSent == 1 || _framesSent % 100 == 0)
                CallLogger.Info($"native share: frame #{_framesSent} sent, encoded={encoded.Length}B {width}x{height}");

            pc.SendVideo(_rtpTimestamp, encoded);
        }
        catch (Exception ex)
        {
            CallLogger.Error("native share encode/send failed", ex);
        }
        finally
        {
            Monitor.Exit(_encodeGate);
        }
    }





    public async Task HandleOfferAsync(string sdp, string iceServersJson)
    {
        if (!_isSharer && _pc is not null && string.Equals(_lastOfferSdp, sdp, StringComparison.Ordinal))
        {
            CallLogger.Info("native share: duplicate offer ignored");
            return;
        }
        _lastOfferSdp = sdp;
        _isSharer = false;


        try { _pc?.close(); } catch { }
        _pc = CreatePeer(iceServersJson);
        var format = new VideoFormat(96, "H264", 90000, null);
        _pc.addTrack(new MediaStreamTrack(format, MediaStreamStatusEnum.RecvOnly));
        _pc.OnVideoFrameReceived += OnEncodedFrameReceived;
        _pc.onicecandidate += OnLocalIceCandidate;

        var result = _pc.SetRemoteDescription(SIPSorcery.SIP.App.SdpType.offer, SDP.ParseSDPDescription(sdp));
        if (result != SetDescriptionResultEnum.OK)
        {
            Fail($"native share: bad offer ({result})");
            return;
        }
        await DrainPendingIceAsync();
        var answer = _pc.createAnswer(null!);
        await _pc.setLocalDescription(answer);
        await _sendSignal("ss-answer", new { sdp = answer.sdp });
        CallLogger.Info("native share: answer sent");
    }

    private void OnEncodedFrameReceived(System.Net.IPEndPoint remote, uint timestamp, byte[] encoded, VideoFormat format)
    {
        try
        {








            EnsureDecodeThread();
            byte[] frameCopy = ArrayPool<byte>.Shared.Rent(encoded.Length);
            Buffer.BlockCopy(encoded, 0, frameCopy, 0, encoded.Length);
            lock (_decodeSlotGate)
            {
                if (_pendingEncodedFrame is not null)
                {
                    _droppedEncoded++;
                    ArrayPool<byte>.Shared.Return(_pendingEncodedFrame);



                    RequestKeyFrame();
                }
                _pendingEncodedFrame = frameCopy;
            }
            _decodeSignal.Release();
        }
        catch (Exception ex)
        {
            CallLogger.Error("native share decode dispatch failed", ex);
        }
    }



    private void RequestKeyFrame()
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastKeyRequestUtc) < 1000) return;
        Interlocked.Exchange(ref _lastKeyRequestUtc, now);
        _ = SendSignalSafe("ss-key", new { });
    }

    private void EnsureDecodeThread()
    {
        if (_decodeThread is not null && _decodeThread.IsAlive) return;
        _decodeThread = new Thread(DecodeLoop) { IsBackground = true, Name = "ss-decode" };
        _decodeThread.Start();
    }

    private void DecodeLoop()
    {



        while (!_disposed)
        {
            try { _decodeSignal.Wait(); }
            catch { return; }
            if (_disposed) return;
            byte[]? encoded;
            lock (_decodeSlotGate)
            {
                encoded = _pendingEncodedFrame;
                _pendingEncodedFrame = null;
            }
            if (encoded is null) continue;
            try
            {


                lock (_decodeGate)
                {
                    try
                    {
                        if (_disposed) return;
                        _h264Decoder ??= new H264Decoder();
                        byte[]? decoded = _h264Decoder.TryDecode(encoded, out int width, out int height);
                        if (decoded is null) continue;






                        int stride = width * 4;
                        int bufferIndex = (int)(_framesDecoded & 3);
                        if (_decodeBuffers[bufferIndex] is null || _decodeBuffers[bufferIndex]!.Length < height * stride)
                            _decodeBuffers[bufferIndex] = new byte[height * stride];
                        byte[] dst = _decodeBuffers[bufferIndex]!;
                        Buffer.BlockCopy(decoded, 0, dst, 0, height * stride);

                        _framesDecoded++;
                        if (_framesDecoded == 1 || _framesDecoded % 100 == 0)
                            CallLogger.Info($"native share: frame #{_framesDecoded} decoded {width}x{height}");
                        FrameDecoded?.Invoke(dst, width, height, stride);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(encoded);
                    }
                }
            }
            catch (Exception ex)
            {
                CallLogger.Error("native share decode failed", ex);
            }
        }
    }

    private long _framesDecoded;
    private long _rtpPackets;
    private long _lastKeyRequestUtc;
    private readonly byte[]?[] _decodeBuffers = new byte[4][];


    private readonly object _decodeSlotGate = new();
    private readonly object _decodeGate = new();
    private byte[]? _pendingEncodedFrame;
    private readonly SemaphoreSlim _decodeSignal = new(0);
    private Thread? _decodeThread;
    private long _droppedEncoded;



    public async Task HandleSignalAsync(string kind, JsonElement data)
    {
        try
        {
            switch (kind)
            {
                case "ss-offer":


                    if (_isSharer) return;
                    string offerSdp = data.GetProperty("sdp").GetString() ?? "";


                    string offerCodec = data.TryGetProperty("codec", out JsonElement c) ? c.GetString() ?? "" : "vp8";
                    if (!string.Equals(offerCodec, "h264", StringComparison.OrdinalIgnoreCase))
                    {
                        Fail($"native share: peer codec '{offerCodec}' not supported (update Wisp on both sides)");
                        return;
                    }
                    await HandleOfferAsync(offerSdp, IceServersJson);
                    break;
                case "ss-answer":
                    if (_pc is null || _isSharer != true) return;
                    string answerSdp = data.GetProperty("sdp").GetString() ?? "";
                    if (_answerReceived) return;
                    var result = _pc.SetRemoteDescription(SIPSorcery.SIP.App.SdpType.answer, SDP.ParseSDPDescription(answerSdp));
                    if (result != SetDescriptionResultEnum.OK) Fail($"native share: bad answer ({result})");
                    else
                    {
                        _answerReceived = true;
                        await DrainPendingIceAsync();
                    }
                    break;
                case "ss-ice":
                    string? candidate = data.GetProperty("candidate").GetString();
                    if (string.IsNullOrWhiteSpace(candidate)) return;


                    if (_pc is null
                        || (_isSharer && !_answerReceived))
                    {
                        lock (_pendingRemoteIce) _pendingRemoteIce.Enqueue(candidate);
                        CallLogger.Info("native share: ice buffered (no pc yet)");
                        return;
                    }
                    _pc.addIceCandidate(new RTCIceCandidateInit { candidate = candidate });
                    break;
                case "ss-key":

                    if (_isSharer)
                    {
                        lock (_encodeGate) _h264Encoder?.ForceKeyFrame();
                        CallLogger.Info("native share: keyframe requested by viewer");
                    }
                    break;
                case "ss-stop":
                    Close("peer stopped sharing");
                    StateChanged?.Invoke(null);
                    break;
            }
        }
        catch (Exception ex)
        {
            CallLogger.Error($"native share signal failed kind={kind}", ex);
        }
        await Task.CompletedTask;
    }

    private async Task DrainPendingIceAsync()
    {
        RTCPeerConnection? pc = _pc;
        if (pc is null) return;
        lock (_pendingRemoteIce)
        {
            while (_pendingRemoteIce.Count > 0)
            {
                string candidate = _pendingRemoteIce.Dequeue();
                try { pc.addIceCandidate(new RTCIceCandidateInit { candidate = candidate }); }
                catch (Exception ex) { CallLogger.Error("native share: buffered ice failed", ex); }
            }
        }
        await Task.CompletedTask;
    }

    public void Stop()
    {
        if (_pc is not null && _isSharer)
        {

            _ = SendSignalSafe("ss-stop", new { });
        }
        Close("stopped");
    }

    private RTCPeerConnection CreatePeer(string iceServersJson)
    {
        var config = new RTCConfiguration { iceServers = ParseIceServers(iceServersJson) };
        var pc = new RTCPeerConnection(config);
        pc.OnVideoFormatsNegotiated += formats =>
            CallLogger.Info("native share: video formats negotiated: " +
                string.Join(",", formats.Select(f => $"{f.FormatName}/{f.FormatID}")));
        pc.OnRtpPacketReceived += (ep, media, pkt) =>
        {
            _rtpPackets++;
            if (_rtpPackets == 1 || _rtpPackets % 300 == 0)
                CallLogger.Info($"native share: rtp packet #{_rtpPackets} media={media} len={pkt.Payload.Length}");
        };
        pc.onconnectionstatechange += state =>
        {
            CallLogger.Info($"native share connection state: {state}");
            if (state == RTCPeerConnectionState.connected) ConnectionChanged?.Invoke(true);
            else if (state is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed)
            {
                ConnectionChanged?.Invoke(false);
                if (state == RTCPeerConnectionState.failed) Fail("native share connection failed");
            }
        };
        return pc;
    }

    private void OnLocalIceCandidate(RTCIceCandidate candidate)
    {
        string? init = candidate.candidate;
        if (string.IsNullOrWhiteSpace(init)) return;
        _ = SendSignalSafe("ss-ice", new { candidate = init });
    }

    private async Task SendSignalSafe(string kind, object data)
    {
        try { await _sendSignal(kind, data); }
        catch (InvalidOperationException)
        {

            CallLogger.Info($"native share: {kind} not sent (call already gone)");
        }
        catch (Exception ex) { CallLogger.Error($"native share send {kind} failed", ex); }
    }

    internal static List<RTCIceServer> ParseIceServers(string iceServersJson)
    {
        var list = new List<RTCIceServer>();
        try
        {
            using var doc = JsonDocument.Parse(iceServersJson);
            if (doc.RootElement.TryGetProperty("iceServers", out JsonElement servers) && servers.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement server in servers.EnumerateArray())
                {
                    var ice = new RTCIceServer();
                    if (server.TryGetProperty("urls", out JsonElement urls))
                    {
                        ice.urls = urls.ValueKind == JsonValueKind.Array
                            ? string.Join(';', urls.EnumerateArray().Select(u => u.GetString()))
                            : urls.GetString();
                    }
                    if (server.TryGetProperty("username", out JsonElement username)) ice.username = username.GetString();
                    if (server.TryGetProperty("credential", out JsonElement credential)) ice.credential = credential.GetString();
                    if (!string.IsNullOrWhiteSpace(ice.urls)) list.Add(ice);
                }
            }
        }
        catch { }
        if (list.Count == 0)
            list.Add(new RTCIceServer { urls = "stun:stun.l.google.com:19302" });
        return list;
    }

    private void Fail(string message)
    {
        CallLogger.Error(message);
        Close(message);
        StateChanged?.Invoke(message);
    }

    private void Close(string reason)
    {
        try { _pc?.close(); } catch { }
        _pc = null;




        lock (_encodeGate)
        {
            try { _h264Encoder?.Dispose(); } catch { }
            _h264Encoder = null;
        }
        lock (_decodeGate)
        {



            _decodeSignal.Release();
            try { _h264Decoder?.Dispose(); } catch { }
            _h264Decoder = null;
        }
        lock (_pendingRemoteIce) _pendingRemoteIce.Clear();
        _lastOfferSdp = null;
        _answerReceived = false;


        _isSharer = false;
    }




    public void CloseSilently() => Close("restart");

    public void Dispose()
    {
        _disposed = true;
        _decodeSignal.Release();
        Close("disposed");
    }
}
