using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Web.WebView2.Core;
using SkiaSharp;

namespace GoPing.Services;

/// <summary>
/// Grabs a poster frame for video messages. A hidden, offscreen WebView2 loads the
/// video, seeks to its first seconds and captures the rendered frame. Results are
/// cached per URL; any failure simply yields null and the bubble keeps its
/// fallback tile.
/// </summary>
public sealed class VideoPosterService : IDisposable
{
    private IntPtr _hwnd;
    private CoreWebView2Environment? _environment;
    private CoreWebView2Controller? _controller;
    private CoreWebView2? _webview;
    private bool _failed;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Bitmap?> _cache = new();

    private const string PageHtml = """
        <!doctype html><html><head><meta charset="utf-8"><style>
        html,body{margin:0;width:100%;height:100%;background:#181C24;overflow:hidden}
        video{width:100%;height:100%;object-fit:cover}
        </style></head><body><video id="v" muted playsinline preload="auto"></video>
        <script>
        const v = document.getElementById('v');
        const post = (m) => { try { window.chrome.webview.postMessage(m); } catch (e) { } };
        v.addEventListener('loadeddata', () => {
            try { v.currentTime = Math.min(1, (v.duration || 2) / 3); } catch (e) { post('error'); }
        });
        v.addEventListener('seeked', () => {
            // A just-seeked frame is often not painted yet; play briefly, then signal.
            v.muted = true;
            const p = v.play();
            if (p && p.catch) p.catch(() => { });
            setTimeout(() => post('frame'), 500);
        });
        v.addEventListener('error', () => post('error'));
        setTimeout(() => post('error'), 12000);
        post('ready');
        </script></body></html>
        """;

    public Task<Bitmap?> GetPosterAsync(string url)
        => Dispatcher.UIThread.InvokeAsync(() => GetPosterOnUiAsync(url));

    private async Task<Bitmap?> GetPosterOnUiAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (_cache.TryGetValue(url, out Bitmap? cached)) return cached;
        await _gate.WaitAsync();
        try
        {
            if (_cache.TryGetValue(url, out cached)) return cached;
            Bitmap? poster = _failed ? null : await CaptureAsync(url);
            _cache[url] = poster;
            if (poster is null) _failed = true; // WebView2 unavailable or broken: stop retrying.
            return poster;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Bitmap?> CaptureAsync(string url)
    {
        TaskCompletionSource<string> signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<CoreWebView2WebMessageReceivedEventArgs>? onMessage = null;
        try
        {
            if (!await EnsureHost()) return null;
            if (_webview is null) return null;

            onMessage = (_, e) =>
            {
                string message = e.TryGetWebMessageAsString();
                if (message is "frame" or "error") signal.TrySetResult(message);
            };
            _webview.WebMessageReceived += onMessage;

            _webview.NavigateToString(PageHtml);
            // Wait until the page signals readiness, then point the video at the URL.
            await WaitAsync(signal.Task, TimeSpan.FromSeconds(10));
            signal = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            string script = "document.getElementById('v').src=" +
                            System.Text.Json.JsonSerializer.Serialize(url) + ";";
            await _webview.ExecuteScriptAsync(script);

            string outcome = await WaitAsync(signal.Task, TimeSpan.FromSeconds(12));
            if (outcome != "frame" || _webview is null) return null;

            using MemoryStream png = new();
            await _webview.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png);
            if (png.Length == 0) return null;
            png.Position = 0;
            // A hidden window often captures a flat grey page: reject single-color
            // frames so the bubble keeps its dark fallback tile instead.
            return IsMeaningfulFrame(png) ? new Bitmap(png) : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (_webview is not null && onMessage is not null)
                _webview.WebMessageReceived -= onMessage;
            try { _ = _webview?.ExecuteScriptAsync("document.getElementById('v').removeAttribute('src');document.getElementById('v').load();"); }
            catch { /* the page may be gone already */ }
        }
    }

    private static bool IsMeaningfulFrame(MemoryStream png)
    {
        try
        {
            png.Position = 0;
            using SKBitmap bitmap = SKBitmap.Decode(png);
            if (bitmap is null || bitmap.Width < 8 || bitmap.Height < 8) return false;
            int sampleX = bitmap.Width / 4;
            int sampleY = bitmap.Height / 4;
            SKColor first = bitmap.GetPixel(sampleX, sampleY);
            for (int gx = 0; gx <= 4; gx++)
            {
                for (int gy = 0; gy <= 4; gy++)
                {
                    if (!bitmap.GetPixel(gx * (bitmap.Width - 1) / 4, gy * (bitmap.Height - 1) / 4)
                            .Equals(first))
                    {
                        return true;
                    }
                }
            }
            return false;
        }
        catch
        {
            return true; // Undecodable capture: let the caller decide.
        }
    }

    private static async Task<T> WaitAsync<T>(Task<T> task, TimeSpan timeout)
    {
        Task completed = await Task.WhenAny(task, Task.Delay(timeout));
        if (completed != task) throw new TimeoutException();
        return await task;
    }

    private async Task<bool> EnsureHost()
    {
        if (_webview is not null) return true;
        if (_failed || !OperatingSystem.IsWindows()) return false;
        try
        {
            _hwnd = CreatePosterWindow();
            if (_hwnd == IntPtr.Zero) return false;

            string userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GoPing", "WebView2Poster");
            _environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            _controller = await _environment.CreateCoreWebView2ControllerAsync(_hwnd);
            // The window itself sits far offscreen; keep the controller visible so
            // CapturePreviewAsync has a rendered frame to grab.
            _controller.Bounds = new System.Drawing.Rectangle(0, 0, 400, 225);
            _controller.IsVisible = true;
            _webview = _controller.CoreWebView2;
            _webview.Settings.AreDefaultContextMenusEnabled = false;
            _webview.Settings.AreDevToolsEnabled = false;
            return true;
        }
        catch
        {
            _failed = true;
            return false;
        }
    }

    // ---------- Offscreen Win32 host window ----------

    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName,
        int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);

    private static IntPtr CreatePosterWindow()
    {
        // The built-in STATIC window class is enough: WebView2 only needs a parent HWND.
        return CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, "STATIC", "",
            WS_POPUP, -24000, -24000, 400, 225, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Drops the in-memory poster cache (used by "clear cache").</summary>
    public void ClearCache() => _cache.Clear();

    public void Dispose()
    {
        _webview = null;
        _controller?.Close();
        _controller = null;
        _environment = null;
        if (_hwnd != IntPtr.Zero)
        {
            _ = DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }
}
