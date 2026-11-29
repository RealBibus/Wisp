using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GoPing.Models;
using GoPing.Services;

namespace GoPing.Avalonia;

public partial class MainWindow : Window
{
    private readonly ApiClient _api;
    private readonly RealtimeClient _realtime;
    private readonly CallService _calls;
    private readonly DispatcherTimer _refreshTimer;
    private NativeWebView? _mediaWebView;
    private NativeWebView? _callWebView;
    private bool _mediaPlayerReady;
    private string? _pendingPlayerUrl;

    public MainWindow(ApiClient api, UserProfile user)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        if (user is null) throw new ArgumentNullException(nameof(user));

        CacheService.ApplyPendingClear();
        _ = MediaImageService.DownloadsDirectory;

        InitializeComponent();

        DataContext = new MainViewModel(this, _api, user);
        ViewModel.CallWebViewFactory = CreateCallWebView;
        ViewModel.ScreenSourceProvider = EnumerateScreenSources;

        // The window owns both realtime and call services, exactly like the Avalonia shell.
        _realtime = new RealtimeClient(_api, OnRealtimeEventAsync, OnRealtimeStatus);
        _calls = new CallService(
            _api,
            json => _realtime.SendAsync(json),
            callId => _realtime.DropPendingSignals(callId));

        ViewModel.Attach(_realtime, _calls);

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _refreshTimer.Tick += async (_, _) => await ViewModel.RefreshAsync();

        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext!;

    private async void MainWindow_Loaded(object? sender, RoutedEventArgs e)
    {
        Loaded -= MainWindow_Loaded;
        try
        {
            await ViewModel.InitializeAsync();
        }
        finally
        {
            _refreshTimer.Start();
            ViewModel.StartRealtime();
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
        ViewModel.Dispose();
        ReleaseWebView(CallWebViewHost);
        ReleaseWebView(MediaWebViewHost);
        _callWebView = null;
        _mediaWebView = null;
    }

    private static void ReleaseWebView(ContentControl host)
    {
        if (host.Content is IDisposable disposable)
        {
            try { disposable.Dispose(); }
            catch
            {
                // The native control may already be gone during shutdown.
            }
        }
        host.Content = null;
    }

    // ---------- Realtime bridge ----------

    private async Task OnRealtimeEventAsync(string payload)
        => await Dispatcher.UIThread.InvokeAsync(
            () => ViewModel.HandleRealtimeEventAsync(payload));

    private void OnRealtimeStatus(RealtimeStatus status, int attempt)
        => Dispatcher.UIThread.Post(() => ViewModel.SetRealtimeStatus(status, attempt));

    // ---------- Custom title bar ----------

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Control? source = e.Source as Control;
        while (source is not null && source != this)
        {
            if (source is Button) return;
            source = source.Parent as Control;
        }
        if (e.ClickCount == 2)
        {
            ToggleWindowState();
            e.Handled = true;
            return;
        }
        BeginMoveDrag(e);
    }

    private void MinimizeButton_Click(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
        e.Handled = true;
    }

    private void MaximizeButton_Click(object? sender, RoutedEventArgs e)
    {
        ToggleWindowState();
        e.Handled = true;
    }

    private void CloseButton_Click(object? sender, RoutedEventArgs e)
    {
        Close();
        e.Handled = true;
    }

    private void ToggleWindowState()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    // ---------- Input ----------

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        MainViewModel vm = ViewModel;
        if (vm.IsPermissionPromptVisible)
        {
            vm.DenyPermissionCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (vm.IsScreenPickerVisible)
        {
            vm.CancelScreenPickerCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (vm.IsProfileOpen)
        {
            vm.CloseProfileCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (vm.IsMediaPreviewOpen)
        {
            vm.CloseMediaPreviewCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (vm.IsForwardOpen)
        {
            vm.IsForwardOpen = false;
            e.Handled = true;
            return;
        }
        if (vm.IsSettingsOpen)
        {
            vm.IsSettingsOpen = false;
            e.Handled = true;
            return;
        }
        if (vm.IsPeerPanelVisible)
        {
            vm.ClosePeerPanelCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (vm.IsConsoleOpen)
        {
            vm.IsConsoleOpen = false;
            e.Handled = true;
            return;
        }
        if (vm.IsEmojiOpen)
        {
            vm.IsEmojiOpen = false;
            e.Handled = true;
            return;
        }
        if (vm.IsPollComposerOpen)
        {
            vm.CancelPollCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (vm.SelectedChat is not null)
        {
            vm.SelectedChat = null;
            e.Handled = true;
        }
    }

    private void ChatSearch_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(ViewModel.ChatSearch))
        {
            ViewModel.ChatSearch = string.Empty;
            e.Handled = true;
        }
    }

    private void MessageBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || (e.KeyModifiers & KeyModifiers.Shift) != 0) return;
        e.Handled = true;
        ViewModel.SendCommand.Execute(null);
    }

    // ---------- Native dialog helpers used by the view model ----------

    public async Task<string?> PickFileAsync(bool audioOnly)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;

        var options = new FilePickerOpenOptions
        {
            Title = audioOnly ? "Choose an audio file" : "Attach any file",
            AllowMultiple = false
        };

        if (audioOnly)
        {
            options.FileTypeFilter = new[]
            {
                new FilePickerFileType("Audio")
                {
                    Patterns = new[] { "*.webm", "*.ogg", "*.opus", "*.mp3", "*.m4a", "*.wav", "*.aac" }
                }
            };
        }

        IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(options);
        if (files.Count == 0) return null;
        return files[0].Path?.LocalPath;
    }

    public async Task<string?> PickSavePathAsync(string suggestedName)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;

        string safeName = string.IsNullOrWhiteSpace(suggestedName)
            ? "media.bin"
            : Path.GetFileName(suggestedName);

        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save media",
            SuggestedFileName = safeName
        });
        return file?.Path?.LocalPath;
    }

    public async Task CopyToClipboardAsync(string text)
    {
        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(text);
    }

    // ---------- Screen share source picker ----------

    private IReadOnlyList<ScreenShareSource> EnumerateScreenSources()
    {
        if (OperatingSystem.IsWindows())
            return EnumerateWindowsScreenSources();

        var list = new List<ScreenShareSource>();
        int index = 0;
        foreach (global::Avalonia.Platform.Screen screen in Screens.All)
        {
            index++;
            global::Avalonia.PixelRect bounds = screen.Bounds;
            list.Add(new ScreenShareSource(
                ScreenShareKind.Monitor,
                $"Screen {index} ({bounds.Width}x{bounds.Height})",
                0,
                bounds.X,
                bounds.Y,
                bounds.Width,
                bounds.Height));
        }
        return list;
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<ScreenShareSource> EnumerateWindowsScreenSources()
    {
        var list = new List<ScreenShareSource>();
        int monitorIndex = 0;
        EnumDisplayMonitors(0, 0, (nint monitor, nint hdc, ref Rect rect, nint data) =>
        {
            monitorIndex++;
            int width = Math.Max(1, rect.Right - rect.Left);
            int height = Math.Max(1, rect.Bottom - rect.Top);
            list.Add(new ScreenShareSource(
                ScreenShareKind.Monitor,
                $"Screen {monitorIndex} ({width}x{height})",
                monitor,
                rect.Left,
                rect.Top,
                width,
                height));
            return true;
        }, 0);

        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window)) return true;
            if (GetWindow(window, GW_OWNER) != 0) return true;
            GetWindowThreadProcessId(window, out uint processId);
            if (processId == Environment.ProcessId) return true;

            int length = GetWindowTextLength(window);
            if (length <= 0) return true;
            var title = new StringBuilder(length + 1);
            GetWindowText(window, title, title.Capacity);
            string name = title.ToString().Trim();
            if (string.IsNullOrWhiteSpace(name) || !GetWindowRect(window, out Rect rect)) return true;

            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width < 120 || height < 80) return true;
            list.Add(new ScreenShareSource(ScreenShareKind.Window, name, window, rect.Left, rect.Top, width, height));
            return true;
        }, 0);

        return list.Take(40).ToList();
    }

    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);
    private delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref Rect lprcMonitor, nint dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(nint window);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out Rect rect);

    private const uint GW_OWNER = 4;

    // ---------- Lazy native WebView hosts ----------

    private NativeWebView CreateCallWebView()
    {
        if (_callWebView is not null) return _callWebView;

        _callWebView = new NativeWebView
        {
            Width = 1,
            Height = 1,
            Opacity = 0,
            IsHitTestVisible = false
        };
        CallWebViewHost.Content = _callWebView;
        return _callWebView;
    }

    private NativeWebView EnsureMediaWebView()
    {
        if (_mediaWebView is not null) return _mediaWebView;

        _mediaWebView = new NativeWebView();
        _mediaWebView.WebMessageReceived += (_, e) => OnMediaWebViewMessage(e.Body ?? string.Empty);
        MediaWebViewHost.Content = _mediaWebView;
        _mediaPlayerReady = false;
        return _mediaWebView;
    }

    // ---------- Media preview player bridge ----------

    public void ShowMediaPlayer(string url)
    {
        _pendingPlayerUrl = url;
        if (_mediaPlayerReady)
        {
            InvokeMediaLoad(url);
            return;
        }

        string player = Path.Combine(AppContext.BaseDirectory, "Assets", "media", "player.html");
        if (!File.Exists(player))
        {
            ViewModel.StatusText = "Media player asset is missing.";
            return;
        }
        EnsureMediaWebView().Navigate(new Uri(player));
    }

    public void HideMediaPlayer()
    {
        _pendingPlayerUrl = null;
        RunMediaPlayerScript("window.gopingPlayer.pause();");
    }

    public void RunMediaPlayerScript(string script)
    {
        if (!_mediaPlayerReady || _mediaWebView is null) return;
        try
        {
            _ = _mediaWebView.InvokeScript(script);
        }
        catch
        {
            // The WebView may be navigating; the next command retries cleanly.
        }
    }

    private void InvokeMediaLoad(string url)
        => RunMediaPlayerScript("window.gopingPlayer.load(" + JsonSerializer.Serialize(url) + ");");

    private void OnMediaWebViewMessage(string body)
    {
        if (GetMediaChannel(body) == "ready")
        {
            _mediaPlayerReady = true;
            if (_pendingPlayerUrl is not null)
            {
                string url = _pendingPlayerUrl;
                _pendingPlayerUrl = null;
                InvokeMediaLoad(url);
            }
        }
        ViewModel.HandleMediaPlayerMessage(body);
    }

    private static string GetMediaChannel(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("channel", out JsonElement channel)
                   && channel.ValueKind == JsonValueKind.String
                ? channel.GetString() ?? string.Empty
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private void PreviewSeekSlider_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is Slider slider) ViewModel.SeekCommand.Execute(slider.Value);
    }

    private void PreviewVolumeSlider_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is Slider slider) ViewModel.SetVolumeCommand.Execute(slider.Value);
    }

    // ---------- Small UI bridge methods ----------

    public void SetPeerPanelWidth(double width)
        => ShellGrid.ColumnDefinitions[3].Width = new GridLength(width);

    public void ScrollToMessagesEnd()
        => MessagesScroll?.ScrollToEnd();

    public void ScrollToMessage(object message)
        => MessagesItemsControl?.ScrollIntoView(message);

    public void FocusMessageBox()
        => MessageBox?.Focus();

    public void CloseWindowFromViewModel()
        => Close();
}
