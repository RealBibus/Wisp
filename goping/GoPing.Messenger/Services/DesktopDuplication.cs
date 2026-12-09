using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.Versioning;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace GoPing.Services;

/// <summary>
/// DXGI Desktop Duplication capture (the same mechanism OBS/Discord use):
/// the GPU composites the desktop, so capture costs a texture copy instead of
/// a slow GDI CopyFromScreen blit, and fullscreen games come out clean.
/// One duplicator per monitor is cached; each acquired frame is copied into a
/// staging texture, mapped to the CPU and returned as a 32bpp GDI Bitmap.
/// On any error the caller falls back to GDI.
/// </summary>
[SupportedOSPlatform("windows")]
public static class DesktopDuplication
{
    private static readonly object Gate = new();
    private static Dictionary<nint, DesktopDuplicator>? _duplicators;

    /// <summary>
    /// Tries to capture <paramref name="desktopRect"/> (virtual-screen coordinates)
    /// of the monitor <paramref name="hMonitor"/>. Returns false when duplication is
    /// unavailable (HDR mode, secure desktop, unsupported) and GDI should be used.
    /// Returns true with a null bitmap when duplication is healthy but no new frame
    /// was presented since the last call (static screen).
    /// </summary>
    public static bool TryCapture(nint hMonitor, System.Drawing.Rectangle desktopRect, out Bitmap? bitmap)
    {
        bitmap = null;
        if (hMonitor == 0 || desktopRect.Width <= 0 || desktopRect.Height <= 0) return false;

        DesktopDuplicator? dup;
        lock (Gate)
        {
            _duplicators ??= new Dictionary<nint, DesktopDuplicator>();
            if (!_duplicators.TryGetValue(hMonitor, out dup))
            {
                if (!DesktopDuplicator.TryCreate(hMonitor, out dup))
                    return false;
                _duplicators[hMonitor] = dup;
            }
        }

        return dup.TryCapture(desktopRect, out bitmap);
    }

    public static void RemoveFromCache(nint hMonitor)
    {
        lock (Gate)
        {
            if (_duplicators is null) return;
            if (_duplicators.TryGetValue(hMonitor, out DesktopDuplicator? dup))
            {
                _duplicators.Remove(hMonitor);
                dup.Dispose();
            }
        }
    }

    public static void DisposeAll()
    {
        lock (Gate)
        {
            if (_duplicators is null) return;
            foreach (DesktopDuplicator dup in _duplicators.Values) dup.Dispose();
            _duplicators.Clear();
        }
    }
}

[SupportedOSPlatform("windows")]
internal sealed class DesktopDuplicator : IDisposable
{
    private readonly nint _monitor;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutputDuplication? _dup;
    private ID3D11Texture2D? _staging;
    private readonly int _outputLeft;
    private readonly int _outputTop;
    private int _frameWidth;
    private int _frameHeight;
    private bool _frameAcquired;
    private DateTimeOffset _recreateBlockedUntil = DateTimeOffset.MinValue;
    private readonly object _captureLock = new();

    private DesktopDuplicator(nint monitor, Vortice.RawRect outputRect)
    {
        _monitor = monitor;
        _outputLeft = outputRect.Left;
        _outputTop = outputRect.Top;
    }

    public static bool TryCreate(nint hMonitor, out DesktopDuplicator duplicator)
    {
        duplicator = null!;
        try
        {
            Result created = DXGI.CreateDXGIFactory1(out IDXGIFactory1? factory);
            if (created.Failure || factory is null) return false;
            using (factory)
            {
                for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1? adapter).Success; a++)
                using (adapter)
                {
                    for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput? output).Success; o++)
                    using (output)
                    {
                        OutputDescription desc = output.Description;
                        if (desc.Monitor != hMonitor) continue;
                        if (desc.Rotation is not (ModeRotation.Identity or ModeRotation.Unspecified))
                            return false; // rotated display — let GDI handle it

                        Result r = D3D11.D3D11CreateDevice(
                            adapter, Vortice.Direct3D.DriverType.Unknown,
                            DeviceCreationFlags.BgraSupport, null,
                            out ID3D11Device? device, out ID3D11DeviceContext? context);
                        if (r.Failure || device is null || context is null)
                        {
                            device?.Dispose();
                            context?.Dispose();
                            return false;
                        }

                        using IDXGIOutput1 output1 = output.QueryInterface<IDXGIOutput1>();
                        IDXGIOutputDuplication? dup = output1.DuplicateOutput(device);
                        if (dup is null)
                        {
                            device.Dispose();
                            context.Dispose();
                            return false;
                        }

                        OutduplDescription dupDesc = dup.Description;
                        if (dupDesc.ModeDescription.Format != Format.B8G8R8A8_UNorm)
                        {
                            // HDR (fp16) desktops would need tonemapping — use GDI there.
                            dup.Dispose();
                            device.Dispose();
                            context.Dispose();
                            return false;
                        }

                        duplicator = new DesktopDuplicator(hMonitor, desc.DesktopCoordinates)
                        {
                            _device = device,
                            _context = context,
                            _dup = dup,
                            _frameWidth = (int)dupDesc.ModeDescription.Width,
                            _frameHeight = (int)dupDesc.ModeDescription.Height
                        };
                        return true;
                    }
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public bool TryCapture(System.Drawing.Rectangle desktopRect, out Bitmap? bitmap)
    {
        bitmap = null;
        // Serialize Map/copy access: the immediate context is not thread-safe and
        // both the picker thumbnails and the live loop call into this.
        lock (_captureLock)
        {
            try
            {
                if (_dup is null || _device is null || _context is null)
                {
                    if (DateTimeOffset.UtcNow < _recreateBlockedUntil) return false;
                    if (!TryRecreate()) return false;
                }

                Result result = _dup!.AcquireNextFrame(0, out OutduplFrameInfo info, out IDXGIResource? resource);
                if (result == Vortice.DXGI.ResultCode.WaitTimeout)
                    return true; // healthy but nothing new — caller keeps the last image
                if (result.Failure)
                {
                    Invalidate();
                    return false;
                }
                _frameAcquired = true;
                using (resource)
                {
                    if (info.AccumulatedFrames == 0 && info.LastPresentTime == 0)
                        return true; // mouse-only tick
                    using ID3D11Texture2D frame = resource!.QueryInterface<ID3D11Texture2D>();

                    int x = Math.Clamp(desktopRect.X - _outputLeft, 0, Math.Max(0, _frameWidth - 1));
                    int y = Math.Clamp(desktopRect.Y - _outputTop, 0, Math.Max(0, _frameHeight - 1));
                    int w = Math.Min(desktopRect.Width, _frameWidth - x);
                    int h = Math.Min(desktopRect.Height, _frameHeight - y);
                    if (w <= 0 || h <= 0) return false;

                    _staging ??= CreateStagingTexture(w, h);
                    var box = new Vortice.Mathematics.Box(x, y, 0, x + w, y + h, 1);
                    _context!.CopySubresourceRegion(_staging, 0, 0, 0, 0, frame, 0, box);

                    bitmap = MapToBitmap(w, h);
                    return bitmap is not null;
                }
            }
            catch
            {
                Invalidate();
                return false;
            }
            finally
            {
                ReleaseFrame();
            }
        }
    }

    private bool TryRecreate()
    {
        DisposeDxgiObjects();
        if (!TryCreate(_monitor, out DesktopDuplicator? fresh))
        {
            // Don't hammer DXGI (e.g. secure desktop on UAC prompts): back off a bit.
            _recreateBlockedUntil = DateTimeOffset.UtcNow.AddSeconds(2);
            return false;
        }
        // Steal the live DXGI objects from the fresh instance; `this` stays in
        // the cache and keeps working.
        _device = fresh._device;
        _context = fresh._context;
        _dup = fresh._dup;
        _staging = fresh._staging;
        _frameWidth = fresh._frameWidth;
        _frameHeight = fresh._frameHeight;
        fresh._device = null; fresh._context = null; fresh._dup = null; fresh._staging = null;
        fresh.Dispose();
        return true;
    }

    private ID3D11Texture2D CreateStagingTexture(int width, int height)
    {
        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None
        };
        return _device!.CreateTexture2D(desc, (Span<SubresourceData>)default);
    }

    private Bitmap? MapToBitmap(int width, int height)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var rect = new System.Drawing.Rectangle(0, 0, width, height);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            MappedSubresource mapped = _context!.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                unsafe
                {
                    byte* src = (byte*)mapped.DataPointer;
                    byte* dst = (byte*)data.Scan0;
                    int srcPitch = (int)mapped.RowPitch;
                    int dstPitch = data.Stride;
                    int rowBytes = width * 4;
                    for (int row = 0; row < height; row++)
                        Buffer.MemoryCopy(src + (nint)row * srcPitch, dst + (nint)row * dstPitch, rowBytes, rowBytes);
                }
            }
            finally
            {
                _context.Unmap(_staging!, 0);
            }
        }
        catch
        {
            bmp.Dispose();
            return null;
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return bmp;
    }

    private void ReleaseFrame()
    {
        if (!_frameAcquired) return;
        try { _dup?.ReleaseFrame(); } catch { }
        _frameAcquired = false;
    }

    private void Invalidate()
    {
        // Desktop duplication dies on mode changes, UAC secure desktop and
        // session switch; drop everything so TryRecreate builds a fresh one.
        DisposeDxgiObjects();
    }

    public void Dispose() => DisposeDxgiObjects();

    private void DisposeDxgiObjects()
    {
        try
        {
            _staging?.Dispose();
            if (_frameAcquired) { try { _dup?.ReleaseFrame(); } catch { } _frameAcquired = false; }
            _dup?.Dispose();
            _context?.Dispose();
            _device?.Dispose();
        }
        catch { }
        _staging = null;
        _dup = null;
        _context = null;
        _device = null;
    }
}
