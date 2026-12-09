using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using GoPing.Services;

namespace GoPing.Avalonia;

/// <summary>
/// Fully native video playback (LibVLC) rendered by Avalonia itself: VLC decodes
/// frames into a managed buffer through SetVideoCallbacks and the buffer is blitted
/// into a WriteableBitmap that controls draw in their OnRender. There is no native
/// child window, so mouse input, overlays and scrolling all behave like any other
/// Avalonia control.
/// </summary>
public sealed class NativeVideoPlayer : IDisposable
{
    private static LibVLC? _sharedLibVlc;

    /// <summary>Routes libvlc errors into the in-app console. The native threads
    /// call this, so only thread-safe AppLog is touched; warnings are skipped to
    /// keep the log readable (player errors also raise EncounteredError).</summary>
    private static void OnSharedVlcLog(object? sender, LogEventArgs e)
    {
        try
        {
            if (e.Level >= LogLevel.Error)
                AppLog.Error("VLC: " + e.Message);
        }
        catch
        {
            // Never let logging kill playback.
        }
    }

    private readonly MediaPlayer _player;
    private Media? _currentMedia;
    // VLC keeps using the previous Media from its input thread even after Stop()
    // returns; disposing it synchronously here crashes natively (c0000005).
    // Retire it instead and release on the next swap or on player disposal.
    private Media? _retiredMedia;
    private GCHandle _bufferPin;
    private byte[]? _buffer;
    private WriteableBitmap? _bitmap;
    private uint _bufferWidth;
    private uint _bufferHeight;
    private uint _bufferStride;
    private int _blitPending;
    private int _createPending;
    private bool _bitmapSizeDirty = true;
    private bool _loop;
    private bool _muted;
    private string? _lastPath;
    private int _volumePercent = 100;
    private bool _disposed;

    /// <summary>Upper bound for the decoded frame width; VLC scales the video down.</summary>
    private readonly uint _maxDecodeWidth;

    public event Action<bool>? PlayStateChanged;
    public event Action<long>? DurationSecondsChanged;
    public event Action? Ended;
    /// <summary>A new frame was written to <see cref="Bitmap"/>; repaint now.</summary>
    public event Action? FrameInvalidated;

    public NativeVideoPlayer(uint maxDecodeWidth = 1600, bool muted = false)
    {
        _maxDecodeWidth = maxDecodeWidth;
        _muted = muted;
        if (_sharedLibVlc is null)
        {
            Core.Initialize();
            // scaletempo: stretch audio on rate changes instead of reconfiguring the
            // audio output (which mutes sound for a couple of seconds);
            // small file-caching: less buffered audio to flush on a rate change.
            // verbose=0 keeps decoder noise (D3D11VA selection, converter probes)
            // out of the native console; errors still reach the log callback below.
            // avcodec-hw=none: with SetVideoCallbacks the D3D11 hardware path
            // repeatedly fails to build a converter and re-inits the device on
            // every video (each attempt is a CPU/GPU spike). Software decode
            // feeds RGBA frames to our callbacks directly and stays smooth.
            _sharedLibVlc = new LibVLC("--no-video-title-show", "--audio-time-stretch",
                "--audio-filter=scaletempo", "--file-caching=200", "--verbose=0",
                "--avcodec-hw=none");
            _sharedLibVlc.Log += OnSharedVlcLog;
        }

        _player = new MediaPlayer(_sharedLibVlc)
        {
            // See the libvlc args above: custom video callbacks need software frames.
            EnableHardwareDecoding = false,
            EnableMouseInput = false,
            EnableKeyInput = false,
            Mute = muted,
            Volume = muted ? 0 : _volumePercent,
        };
        _player.SetVideoFormatCallbacks(OnVideoFormat, OnVideoCleanup);
        _player.SetVideoCallbacks(OnVideoLock, OnVideoUnlock, OnVideoDisplay);

        _player.LengthChanged += (_, e) =>
        {
            long seconds = Math.Max(0, e.Length / 1000);
            Dispatcher.UIThread.Post(() => DurationSecondsChanged?.Invoke(seconds));
        };
        _player.Playing += (_, _) =>
        {
            // VLC applies mute/volume only when its audio output is created, which
            // can drop the values set before playback started — reassert them.
            _player.Mute = _muted;
            _player.Volume = _muted ? 0 : _volumePercent;
            Dispatcher.UIThread.Post(() => PlayStateChanged?.Invoke(true));
        };
        _player.Paused += (_, _) => Dispatcher.UIThread.Post(() => PlayStateChanged?.Invoke(false));
        _player.Stopped += (_, _) => Dispatcher.UIThread.Post(() => PlayStateChanged?.Invoke(false));
        _player.EncounteredError += (_, _) => Dispatcher.UIThread.Post(() => PlayStateChanged?.Invoke(false));
        _player.EndReached += (_, _) => Dispatcher.UIThread.Post(ReplayOrEnd);
    }

    /// <summary>The latest decoded frame; drawn by <c>VideoSurface</c>.</summary>
    public WriteableBitmap? Bitmap => _bitmap;

    public bool IsPlaying => _player.State == VLCState.Playing;

    /// <summary>Current playback position in milliseconds (for the smooth seek slider).</summary>
    public long CurrentTimeMs => _player.Time;

    public bool Loop
    {
        get => _loop;
        set => _loop = value;
    }

    public void Play(string localPath)
    {
        if (_disposed) return;
        _lastPath = localPath;
        _player.Stop();
        RetireCurrentMedia();
        _bitmapSizeDirty = true;
        _currentMedia = new Media(_sharedLibVlc!, new Uri(localPath));
        _player.Media = _currentMedia;
        _player.Play();
    }

    public void TogglePlay()
    {
        switch (_player.State)
        {
            case VLCState.Playing:
                _player.Pause();
                break;
            case VLCState.Paused:
                _player.Play();
                break;
            // Ended (or otherwise idle) with media loaded: VLC cannot resume from
            // the end — restart the media from the beginning.
            case VLCState.Ended:
            case VLCState.Stopped:
            case VLCState.NothingSpecial:
                if (_currentMedia is not null)
                {
                    _player.Stop();
                    _player.Play();
                }
                break;
            default:
                if (_currentMedia is not null) _player.Play();
                break;
        }
    }

    public void Stop()
    {
        if (_disposed) return;
        _loop = false;
        _player.Stop();
        _player.Media = null;
        RetireCurrentMedia();
    }

    private void RetireCurrentMedia()
    {
        // One-generation delay: the media swapped out here may still be referenced
        // by VLC's input thread; it is safe to release once the next media plays.
        _retiredMedia?.Dispose();
        _retiredMedia = _currentMedia;
        _currentMedia = null;
    }

    public void Pause() => _player.Pause();

    public void SetTimeMs(long ms) => _player.Time = Math.Max(0, ms);

    private float _rate = 1f;

    public void SetRate(float rate)
    {
        if (Math.Abs(rate - _rate) < 0.001f) return;
        _rate = rate;
        _player.SetRate(rate);
    }

    public void SetVolumePercent(double percent)
    {
        int clamped = Math.Clamp((int)Math.Round(percent), 0, 125);
        _volumePercent = clamped;
        _muted = clamped <= 0;
        _player.Volume = clamped;
        _player.Mute = _muted;
    }

    // ---------- VLC video callbacks (VLC threads) ----------

    private uint OnVideoFormat(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height,
        ref uint pitches, ref uint lines)
    {
        // RV32 = BGRA, matching Avalonia's Bgra8888 pixel format.
        byte[] chromaBytes = { (byte)'R', (byte)'V', (byte)'3', (byte)'2', (byte)0 };
        Marshal.Copy(chromaBytes, 0, chroma, chromaBytes.Length);

        uint targetWidth = Math.Min(width, _maxDecodeWidth);
        if (targetWidth == 0) targetWidth = 320;
        uint targetHeight = Math.Max(1u, height * targetWidth / Math.Max(1u, width));

        width = targetWidth;
        height = targetHeight;
        pitches = targetWidth * 4;
        lines = targetHeight;

        _bufferWidth = targetWidth;
        _bufferHeight = targetHeight;
        _bufferStride = pitches;
        _buffer = new byte[pitches * lines];
        if (_bufferPin.IsAllocated) _bufferPin.Free();
        _bufferPin = GCHandle.Alloc(_buffer, GCHandleType.Pinned);

        // Don't swap in an empty bitmap here: at every media (re)start — including
        // each loop restart of a wallpaper — that left a blank frame visible as a
        // gray flash. Keep rendering the previous bitmap until the first frame of
        // the new media has been decoded; OnVideoDisplay then creates the bitmap.
        _bitmapSizeDirty = true;
        return 1;
    }

    private void OnVideoCleanup(ref IntPtr opaque)
    {
    }

    private IntPtr OnVideoLock(IntPtr opaque, IntPtr planes)
    {
        if (_buffer is not null && _bufferPin.IsAllocated)
            Marshal.WriteIntPtr(planes, _bufferPin.AddrOfPinnedObject());
        return IntPtr.Zero;
    }

    private void OnVideoUnlock(IntPtr opaque, IntPtr picture, IntPtr planes)
    {
    }

    private void OnVideoDisplay(IntPtr opaque, IntPtr picture)
    {
        if (_buffer is null) return;

        // First frame after a (re)start: create the bitmap now, with real pixels
        // blitted in, so the previous frame keeps showing until this moment.
        if (_bitmapSizeDirty)
        {
            if (Interlocked.Exchange(ref _createPending, 1) == 1) return;
            byte[] buffer = _buffer;
            uint stride = _bufferStride;
            uint height = _bufferHeight;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    if (_disposed) return;
                    var bitmap = new WriteableBitmap(
                        new PixelSize((int)_bufferWidth, (int)_bufferHeight),
                        new Vector(96, 96),
                        global::Avalonia.Platform.PixelFormat.Bgra8888);
                    BlitFrame(bitmap, buffer, stride, height);
                    _bitmap = bitmap;
                    _bitmapSizeDirty = false;
                    FrameInvalidated?.Invoke();
                }
                catch
                {
                    // The player was torn down between the post and this run.
                }
                finally
                {
                    Interlocked.Exchange(ref _createPending, 0);
                }
            });
            return;
        }

        if (_bitmap is null) return;
        if (Interlocked.Exchange(ref _blitPending, 1) == 1) return;
        byte[] blitBuffer = _buffer;
        uint blitStride = _bufferStride;
        uint blitHeight = _bufferHeight;
        WriteableBitmap target = _bitmap;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                BlitFrame(target, blitBuffer, blitStride, blitHeight);
                FrameInvalidated?.Invoke();
            }
            finally
            {
                Interlocked.Exchange(ref _blitPending, 0);
            }
        });
    }

    private static unsafe void BlitFrame(WriteableBitmap bitmap, byte[] buffer, uint stride, uint height)
    {
        using global::Avalonia.Platform.ILockedFramebuffer fb = bitmap.Lock();
        int copyPerRow = Math.Min((int)stride, fb.RowBytes);
        fixed (byte* src = buffer)
        {
            byte* dst = (byte*)fb.Address;
            for (uint y = 0; y < height; y++)
            {
                Buffer.MemoryCopy(src + y * stride, dst + (long)y * fb.RowBytes, copyPerRow, copyPerRow);
            }
        }
    }

    private async void ReplayOrEnd()
    {
        // _currentMedia is a managed flag: reading the native MediaPlayer.Media
        // getter here crashed the process when the surface had just been released
        // (race with Dispose during chat re-renders).
        if (_disposed)
        {
            Ended?.Invoke();
            return;
        }
        if (!_loop || _lastPath is null)
        {
            PlayStateChanged?.Invoke(false);
            Ended?.Invoke();
            return;
        }
        // VLC cannot be restarted synchronously from EndReached, and a bare
        // Stop+Play reuses a torn-down pipeline that can fail to rebuild (the
        // video then just freezes). Reopen the media fully instead — the same
        // proven path used when switching videos.
        await Task.Delay(120);
        if (_disposed || !_loop || _lastPath is null) return;
        try
        {
            Play(_lastPath);
        }
        catch
        {
            // The player was torn down between the check and the replay; nothing to do.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _player.Stop();
            _player.Dispose();
            _currentMedia?.Dispose();
            _retiredMedia?.Dispose();
        }
        catch
        {
            // Native teardown during shutdown can fail; nothing to recover.
        }
        if (_bufferPin.IsAllocated) _bufferPin.Free();
    }
}
