using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using Wisp.Services;

namespace Wisp.Avalonia;








public sealed class NativeVideoPlayer : IDisposable
{
    private static LibVLC? _sharedLibVlc;




    private static void OnSharedVlcLog(object? sender, LogEventArgs e)
    {
        try
        {
            if (e.Level >= LogLevel.Error)
            {
                string message = e.Message ?? string.Empty;
                if (message.Contains("Failed to set on top", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("cannot peek", StringComparison.OrdinalIgnoreCase))
                    return;
                AppLog.Error("VLC: " + message);
            }
        }
        catch
        {

        }
    }

    private readonly MediaPlayer _player;
    private Media? _currentMedia;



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


    private readonly uint _maxDecodeWidth;

    public event Action<bool>? PlayStateChanged;
    public event Action<long>? DurationSecondsChanged;
    public event Action? Ended;

    public event Action? FrameInvalidated;

    public NativeVideoPlayer(uint maxDecodeWidth = 1600, bool muted = false)
    {
        _maxDecodeWidth = maxDecodeWidth;
        _muted = muted;
        if (_sharedLibVlc is null)
        {
            Core.Initialize();









            _sharedLibVlc = new LibVLC("--no-video-title-show", "--audio-time-stretch",
                "--audio-filter=scaletempo", "--file-caching=200", "--verbose=0",
                "--avcodec-hw=none");
            _sharedLibVlc.Log += OnSharedVlcLog;
        }

        _player = new MediaPlayer(_sharedLibVlc)
        {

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


            _player.Mute = _muted;
            _player.Volume = _muted ? 0 : _volumePercent;
            Dispatcher.UIThread.Post(() => PlayStateChanged?.Invoke(true));
        };
        _player.Paused += (_, _) => Dispatcher.UIThread.Post(() => PlayStateChanged?.Invoke(false));
        _player.Stopped += (_, _) => Dispatcher.UIThread.Post(() => PlayStateChanged?.Invoke(false));
        _player.EncounteredError += (_, _) => Dispatcher.UIThread.Post(() => PlayStateChanged?.Invoke(false));
        _player.EndReached += (_, _) => Dispatcher.UIThread.Post(ReplayOrEnd);
    }


    public WriteableBitmap? Bitmap => _bitmap;

    public bool IsPlaying => _player.State == VLCState.Playing;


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



    private uint OnVideoFormat(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height,
        ref uint pitches, ref uint lines)
    {

        byte[] chromaBytes = { (byte)'R', (byte)'V', (byte)'3', (byte)'2', (byte)0 };
        Marshal.Copy(chromaBytes, 0, chroma, chromaBytes.Length);

        // Размеры НЕ меняем: попытка даунскейла здесь ломала создание video-конвертера
        // у VLC ("Failed to create video converter"), кадры не приходили и превью было
        // чёрным. Масштабирование делает VideoSurface/Image на рендере.
        pitches = width * 4;
        lines = height;

        _bufferWidth = width;
        _bufferHeight = height;
        _bufferStride = pitches;
        _buffer = new byte[checked(pitches * lines)];
        if (_bufferPin.IsAllocated) _bufferPin.Free();
        _bufferPin = GCHandle.Alloc(_buffer, GCHandleType.Pinned);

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




        await Task.Delay(120);
        if (_disposed || !_loop || _lastPath is null) return;
        try
        {
            Play(_lastPath);
        }
        catch
        {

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

        }
        if (_bufferPin.IsAllocated) _bufferPin.Free();
    }
}
