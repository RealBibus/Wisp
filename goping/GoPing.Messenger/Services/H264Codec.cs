using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace GoPing.Services;

/// <summary>
/// H264 encode/decode through FFmpeg (avcodec + swscale). Hardware encoders are
/// preferred in order: h264_nvenc (NVIDIA) → h264_mf (any GPU via Media
/// Foundation) → libopenh264 (software fallback). On an RTX 3050, 1080p encode
/// costs ~5-6 ms/frame versus ~26 ms for the old software VP8 path.
/// Frame payloads are Annex-B byte streams (start codes) — the same layout
/// SIPSorcery's H264 depacketisation hands back on the receive side, verified
/// by an in-process two-peer transport probe.
/// </summary>
public static class H264Codec
{
    static H264Codec() => ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);

    /// <summary>First available hardware encoder, or the software fallback.</summary>
    public static unsafe string PickEncoderName()
    {
        foreach (string name in new[] { "h264_nvenc", "h264_mf", "libopenh264" })
        {
            if (ffmpeg.avcodec_find_encoder_by_name(name) != null) return name;
        }
        throw new NotSupportedException("no H264 encoder found in the bundled FFmpeg");
    }
}

public sealed unsafe class H264Encoder : IDisposable
{
    private readonly AVCodecContext* _ctx;
    private readonly AVFrame* _frame;
    private SwsContext* _sws;
    private readonly int _width;
    private readonly int _height;
    private long _pts;
    private bool _forceKey = true;
    private byte[] _out = new byte[1 << 16];
    private bool _disposed;

    public H264Encoder(int width, int height, uint bitrateKbps)
    {
        _width = width;
        _height = height;
        string name = H264Codec.PickEncoderName();
        AVCodec* codec = ffmpeg.avcodec_find_encoder_by_name(name);
        _ctx = ffmpeg.avcodec_alloc_context3(codec);
        _ctx->width = width;
        _ctx->height = height;
        _ctx->pix_fmt = AVPixelFormat.AV_PIX_FMT_YUV420P;
        // The RTP timestamp doubles as the encoder pts: both run on a 90kHz clock.
        _ctx->time_base = new AVRational { num = 1, den = 90000 };
        _ctx->framerate = new AVRational { num = 60, den = 1 };
        _ctx->max_b_frames = 0;      // no reorder delay: encode → send → decode → show
        _ctx->gop_size = 60;
        _ctx->bit_rate = Math.Max(500, bitrateKbps) * 1000;
        if (name == "h264_nvenc")
        {
            ffmpeg.av_opt_set(_ctx->priv_data, "preset", "p2", 0);   // p1 fastest; p2 ≈ same speed here
            ffmpeg.av_opt_set(_ctx->priv_data, "tune", "ull", 0);    // ultra low latency
            ffmpeg.av_opt_set(_ctx->priv_data, "rc", "cbr", 0);
            ffmpeg.av_opt_set(_ctx->priv_data, "forced-idr", "1", 0);
            ffmpeg.av_opt_set_int(_ctx->priv_data, "delay", 0, 0);
        }
        else
        {
            ffmpeg.av_opt_set(_ctx->priv_data, "preset", "ultrafast", 0);
            ffmpeg.av_opt_set(_ctx->priv_data, "tune", "zerolatency", 0);
        }
        int ret = ffmpeg.avcodec_open2(_ctx, codec, null);
        if (ret < 0) throw new InvalidOperationException($"avcodec_open2({name}) failed: {ret}");

        _frame = ffmpeg.av_frame_alloc();
        _frame->format = (int)AVPixelFormat.AV_PIX_FMT_YUV420P;
        _frame->width = width;
        _frame->height = height;
        ffmpeg.av_frame_get_buffer(_frame, 0);
        _sws = ffmpeg.sws_getContext(width, height, AVPixelFormat.AV_PIX_FMT_BGRA,
            width, height, AVPixelFormat.AV_PIX_FMT_YUV420P, 2 /* SWS_BILINEAR */, null, null, null);
        CallLogger.Info($"h264 encoder: {name} {width}x{height} @ {bitrateKbps}kbps");
    }

    /// <summary>Encodes one BGRA frame (any row stride) into an Annex-B byte stream.</summary>
    public byte[] Encode(byte[] bgra, int stride)
    {
        if (_disposed) return Array.Empty<byte>();
        var pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        try
        {
            var src = new byte*[] { (byte*)pin.AddrOfPinnedObject(), null, null, null };
            var srcStride = new[] { stride, 0, 0, 0 };
            ffmpeg.av_frame_make_writable(_frame);
            ffmpeg.sws_scale(_sws, src, srcStride, 0, _height, _frame->data.ToArray(), _frame->linesize.ToArray());
            _frame->pts = _pts;
            if (_forceKey)
            {
                _frame->pict_type = AVPictureType.AV_PICTURE_TYPE_I;
                _forceKey = false;
            }
            else
            {
                _frame->pict_type = AVPictureType.AV_PICTURE_TYPE_NONE;
            }
            int ret = ffmpeg.avcodec_send_frame(_ctx, _frame);
            if (ret < 0)
            {
                CallLogger.Error($"h264 send_frame failed: {ret}");
                return Array.Empty<byte>();
            }
        }
        finally
        {
            pin.Free();
        }

        int len = 0;
        while (true)
        {
            AVPacket* pkt = ffmpeg.av_packet_alloc();
            int ret = ffmpeg.avcodec_receive_packet(_ctx, pkt);
            if (ret < 0)
            {
                ffmpeg.av_packet_unref(pkt);
                break;
            }
            if (len + pkt->size > _out.Length) Array.Resize(ref _out, Math.Max(_out.Length * 2, len + pkt->size));
            Marshal.Copy((IntPtr)pkt->data, _out, len, pkt->size);
            len += pkt->size;
            ffmpeg.av_packet_unref(pkt);
        }
        return len == _out.Length ? _out : _out.AsSpan(0, len).ToArray();
    }

    public void ForceKeyFrame() => _forceKey = true;

    /// <summary>Advances the 90kHz pts by the given RTP tick count.</summary>
    public void AdvancePts(uint ticks) => _pts += ticks;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AVCodecContext* ctx = _ctx;
        ffmpeg.avcodec_free_context(&ctx);
        AVFrame* f = _frame;
        ffmpeg.av_frame_free(&f);
        SwsContext* sws = _sws;
        ffmpeg.sws_freeContext(sws);
        _sws = null;
    }
}

public sealed unsafe class H264Decoder : IDisposable
{
    private readonly AVCodecContext* _ctx;
    private AVFrame* _frame;
    private SwsContext* _sws;
    private byte[]? _out;
    private int _swsW;
    private int _swsH;
    private bool _disposed;

    public H264Decoder()
    {
        AVCodec* codec = ffmpeg.avcodec_find_decoder(AVCodecID.AV_CODEC_ID_H264);
        _ctx = ffmpeg.avcodec_alloc_context3(codec);
        _ctx->flags |= ffmpeg.AV_CODEC_FLAG_LOW_DELAY;
        int ret = ffmpeg.avcodec_open2(_ctx, codec, null);
        if (ret < 0) throw new InvalidOperationException($"decoder open failed: {ret}");
        _frame = ffmpeg.av_frame_alloc();
        CallLogger.Info("h264 decoder: ready");
    }

    /// <summary>
    /// Decodes one Annex-B frame. Returns the BGRA pixels (w*h*4, tightly
    /// packed) in a reused internal buffer — copy out before the next call —
    /// or null when the decoder has no complete frame yet (it may buffer the
    /// first packets until SPS/PPS arrive).
    /// </summary>
    public byte[]? TryDecode(byte[] annexB, out int width, out int height)
    {
        width = 0; height = 0;
        if (_disposed || annexB.Length == 0) return null;
        var pin = GCHandle.Alloc(annexB, GCHandleType.Pinned);
        try
        {
            AVPacket* pkt = ffmpeg.av_packet_alloc();
            pkt->data = (byte*)pin.AddrOfPinnedObject();
            pkt->size = annexB.Length;
            int ret = ffmpeg.avcodec_send_packet(_ctx, pkt);
            ffmpeg.av_packet_unref(pkt);
            if (ret < 0) return null;

            ret = ffmpeg.avcodec_receive_frame(_ctx, _frame);
            if (ret < 0) return null;
            width = _frame->width;
            height = _frame->height;
            int stride = width * 4;
            int needed = height * stride;
            if (_out is null || _out.Length < needed) _out = new byte[needed];
            byte[] outBgra = _out;

            if (_sws is null || _swsW != width || _swsH != height)
            {
                SwsContext* sws = _sws;
        ffmpeg.sws_freeContext(sws);
        _sws = null;
                _sws = ffmpeg.sws_getContext(width, height, AVPixelFormat.AV_PIX_FMT_YUV420P,
                    width, height, AVPixelFormat.AV_PIX_FMT_BGRA, 2 /* SWS_BILINEAR */, null, null, null);
                _swsW = width;
                _swsH = height;
            }
            var dst = new byte*[] { (byte*)Marshal.UnsafeAddrOfPinnedArrayElement(outBgra, 0), null, null, null };
            var dstStride = new[] { stride, 0, 0, 0 };
            ffmpeg.sws_scale(_sws, _frame->data.ToArray(), _frame->linesize.ToArray(), 0, height, dst, dstStride);
            ffmpeg.av_frame_unref(_frame);
            return outBgra;
        }
        finally
        {
            pin.Free();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AVCodecContext* ctx = _ctx;
        ffmpeg.avcodec_free_context(&ctx);
        AVFrame* f = _frame;
        ffmpeg.av_frame_free(&f);
        SwsContext* sws = _sws;
        ffmpeg.sws_freeContext(sws);
        _sws = null;
    }
}
