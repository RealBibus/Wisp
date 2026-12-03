using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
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
    private readonly Services.VideoPosterService _videoPosters = new();
    private NativeWebView? _callWebView;
    private NativeWebView? _voiceWebView;

    private IVoiceRecorderWebView? _voiceRecorderBridge;
    private object? _voiceCoreWebView2;
    // Keep the managed CoreWebView2 wrapper alive: the PermissionRequested sink is
    // released when the wrapper is collected, and WebView2 falls back to its own UI.
    private object? _callCoreWebView2;
    private bool _scrollToEndPending;
    private bool _scrollToEndLayoutSettled;
    private int _scrollToEndAttempts;
    private bool _applyingPendingScroll;
    private object? _pendingScrollTarget;
    private double? _pendingScrollOffset;
    private bool _stickToBottom = true;
    private bool _resizingSidebar;
    private double _sidebarStartWidth;
    private double _sidebarResizeStartX;

    public MainWindow(ApiClient api, UserProfile user)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        if (user is null) throw new ArgumentNullException(nameof(user));

        CacheService.ApplyPendingClear();
        _ = MediaImageService.DownloadsDirectory;

        InitializeComponent();

        // Button marks pointer events as handled, so attach on the tunnel route with
        // handledEventsToo to keep hold-to-record reliable on every platform.
        VoiceMic.AddHandler(PointerPressedEvent, VoiceMic_PointerPressed,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        VoiceMic.AddHandler(PointerReleasedEvent, VoiceMic_PointerReleased,
            RoutingStrategies.Tunnel, handledEventsToo: true);

        DataContext = new MainViewModel(this, _api, user);
        ViewModel.CallWebViewFactory = CreateCallWebView;
        ViewModel.VoiceRecorderWebViewFactory = CreateVoiceRecorderWebView;
        ViewModel.ScreenSourceProvider = EnumerateScreenSources;
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.ChatBackgroundBrush)
                || args.PropertyName == nameof(MainViewModel.ChatBackgroundMotion))
            {
                StartParallaxLoop();
            }
            else if (args.PropertyName == nameof(MainViewModel.IsMessageMenuOpen))
            {
                if (ViewModel.IsMessageMenuOpen) PlayMessageMenuOpenAnimation();
            }
            else if (args.PropertyName == nameof(MainViewModel.IsMediaPreviewOpen)
                     && !ViewModel.IsMediaPreviewOpen)
            {
                // The player overlay is gone — drop its right-click popup too.
                ClosePlayerMenu();
            }
        };
        MessagesScroll.LayoutUpdated += MessagesScroll_LayoutUpdated;
        MessagesScroll.ScrollChanged += MessagesScroll_ScrollChanged;
        MessagesScroll.AddHandler(PointerWheelChangedEvent, MessagesScroll_PointerWheelChanged,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        MessagesScroll.AddHandler(PointerPressedEvent, MessagesScroll_PointerPressed,
            RoutingStrategies.Tunnel, handledEventsToo: true);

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

    /// <summary>Poster frame for a video message, or null when unavailable.</summary>
    public Task<Bitmap?> GetVideoPosterAsync(string url) => _videoPosters.GetPosterAsync(url);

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
            _parallaxWindowHandle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            StartParallaxLoop();
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
        MessagesScroll.LayoutUpdated -= MessagesScroll_LayoutUpdated;
        MessagesScroll.ScrollChanged -= MessagesScroll_ScrollChanged;
        MessagesScroll.RemoveHandler(PointerWheelChangedEvent, MessagesScroll_PointerWheelChanged);
        MessagesScroll.RemoveHandler(PointerPressedEvent, MessagesScroll_PointerPressed);
        ViewModel.Dispose();
        _videoPosters.Dispose();
        ReleaseWebView(CallWebViewHost);
        ReleaseWebView(CallSelfPreviewHost);
        ReleaseWebView(CallVideoHost);
        ReleaseWebView(VoiceRecorderWebViewHost);
        _callWebView = null;
        _callCoreWebView2 = null;
        _voiceWebView = null;
        _voiceRecorderBridge = null;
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
        if (vm.IsMessageMenuOpen)
        {
            vm.CloseMessageMenu();
            e.Handled = true;
            return;
        }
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
            return;
        }

        if (e.Key == Key.Enter)
        {
            ViewModel.StartChatWithFirstResultCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void ChatSearch_GotFocus(object? sender, GotFocusEventArgs e)
        => ViewModel.ShowSearchFilters();

    private void ChatSearch_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(ViewModel.ChatSearch) || ViewModel.IsGlobalFilterSelected)
            ViewModel.ShowSearchFilters();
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
        if (OperatingSystem.IsWindows()) AttachCallWebView2Permissions(_callWebView);
        _callWebView.WebMessageReceived += (_, e) => ViewModel.HandleCallBridgeMessage(e.Body ?? string.Empty);
        _callWebView.NavigationCompleted += (_, _) => ApplyCallPageMode();
        CallWebViewHost.Content = _callWebView;
        return _callWebView;
    }

    private void ApplyCallPageMode()
    {
        if (_callWebView is null) return;
        bool selfOnly = ViewModel.IsSelfPreviewVisible && !ViewModel.IsCallVideoVisible;
        _ = _callWebView.InvokeScript(
            selfOnly
                ? "document.body.classList.add('self-only')"
                : "document.body.classList.remove('self-only')");
    }

    public void ShowCallVideo(bool show)
    {
        if (_callWebView is null) return;

        if (ReferenceEquals(CallVideoHost.Content, _callWebView)) CallVideoHost.Content = null;
        if (ReferenceEquals(CallWebViewHost.Content, _callWebView)) CallWebViewHost.Content = null;
        if (ReferenceEquals(CallSelfPreviewHost.Content, _callWebView)) CallSelfPreviewHost.Content = null;

        if (show)
        {
            _callWebView.Width = double.NaN;
            _callWebView.Height = double.NaN;
            _callWebView.Opacity = 1;
            _callWebView.IsHitTestVisible = true;
            CallVideoHost.Content = _callWebView;
        }
        else
        {
            _callWebView.Width = 1;
            _callWebView.Height = 1;
            _callWebView.Opacity = 0;
            _callWebView.IsHitTestVisible = false;
            CallWebViewHost.Content = _callWebView;
        }
        ApplyCallPageMode();
    }

    public void ShowCallSelfPreview(bool show)
    {
        if (_callWebView is null) return;

        if (ReferenceEquals(CallVideoHost.Content, _callWebView)) CallVideoHost.Content = null;
        if (ReferenceEquals(CallWebViewHost.Content, _callWebView)) CallWebViewHost.Content = null;
        if (ReferenceEquals(CallSelfPreviewHost.Content, _callWebView)) CallSelfPreviewHost.Content = null;

        const double width = 220;
        const double height = 140;
        CallSelfPreviewHost.Width = show ? width : 1;
        CallSelfPreviewHost.Height = show ? height : 1;
        CallSelfPreviewHost.Opacity = show ? 1 : 0;

        if (show)
        {
            _callWebView.Width = width;
            _callWebView.Height = height;
            _callWebView.Opacity = 1;
            _callWebView.IsHitTestVisible = false;
            CallSelfPreviewHost.Content = _callWebView;
        }
        else
        {
            _callWebView.Width = 1;
            _callWebView.Height = 1;
            _callWebView.Opacity = 0;
            _callWebView.IsHitTestVisible = false;
            CallWebViewHost.Content = _callWebView;
        }
        ApplyCallPageMode();
    }

    [SupportedOSPlatform("windows")]
    private void AttachVoiceWebView2Permissions(NativeWebView view)
    {
        view.AdapterCreated += (_, args) =>
        {
            try
            {
                IPlatformHandle? handle = args.TryGetPlatformHandle();
                if (handle is not IWindowsWebView2PlatformHandle webview2
                    || webview2.CoreWebView2 == IntPtr.Zero) return;

                var core = Microsoft.Web.WebView2.Core.CoreWebView2
                    .CreateFromComICoreWebView2(webview2.CoreWebView2);
                core.PermissionRequested += (_, permission) =>
                {
                    // The recorder lives in a hidden WebView, so the native permission
                    // bubble is never clickable. The app already asked the user in its own
                    // custom prompt; mirror that decision to the browser engine.
                    permission.State = permission.PermissionKind
                        == Microsoft.Web.WebView2.Core.CoreWebView2PermissionKind.Microphone
                            ? Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Allow
                            : Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Deny;
                };
                _voiceCoreWebView2 = core;
                AppLog.Info("Voice: WebView2 microphone permission handler attached");
            }
            catch (Exception ex)
            {
                AppLog.Warn("Voice: could not attach WebView2 permission handler: " + ex.Message);
            }
        };
    }

    [SupportedOSPlatform("windows")]
    private void AttachCallWebView2Permissions(NativeWebView view)
    {
        view.AdapterCreated += (_, args) =>
        {
            // CoreWebView2 is sometimes not ready during AdapterCreated. Retry on the
            // dispatcher until it is, or the PermissionRequested sink is never attached.
            void TryAttach(int attempt)
            {
                try
                {
                    IPlatformHandle? handle = args.TryGetPlatformHandle();
                    if (handle is not IWindowsWebView2PlatformHandle webview2
                        || webview2.CoreWebView2 == IntPtr.Zero)
                    {
                        if (attempt < 40)
                        {
                            Dispatcher.UIThread.Post(() => TryAttach(attempt + 1), DispatcherPriority.Background);
                        }
                        else
                        {
                            AppLog.Warn("Call: CoreWebView2 never became ready; native permission UI may appear");
                        }
                        return;
                    }

                    var core = Microsoft.Web.WebView2.Core.CoreWebView2
                        .CreateFromComICoreWebView2(webview2.CoreWebView2);
                    // Store the wrapper as a field; otherwise GC removes the COM event sink and
                    // WebView2 starts showing its native permission bubble again.
                    _callCoreWebView2 = core;
                    core.PermissionRequested += (_, permission) =>
                    {
                        // The app shows its own permission prompt before starting/accepting calls.
                        // Allow call-related browser permissions so WebView2 doesn't show its own UI.
                        permission.State = permission.PermissionKind switch
                        {
                            Microsoft.Web.WebView2.Core.CoreWebView2PermissionKind.Microphone =>
                                Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Allow,
                            Microsoft.Web.WebView2.Core.CoreWebView2PermissionKind.Camera =>
                                Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Allow,
                            _ => permission.State
                        };
                        AppLog.Info($"Call: browser permission {permission.PermissionKind} at {permission.Uri} -> {permission.State}");
                    };
                    core.NavigationCompleted += (_, _) => GrantCallBrowserPermissions(core);
                    GrantCallBrowserPermissions(core);
                    AppLog.Info("Call: WebView2 permission handler attached");
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Call: could not attach WebView2 permission handler: " + ex.Message);
                }
            }

            TryAttach(0);
        };
    }

    [SupportedOSPlatform("windows")]
    private static void GrantCallBrowserPermissions(Microsoft.Web.WebView2.Core.CoreWebView2 core)
    {
        try
        {
            string source = core.Source;
            if (string.IsNullOrWhiteSpace(source)
                || source == "about:blank"
                || !Uri.TryCreate(source, UriKind.Absolute, out Uri? uri)) return;

            // SetPermissionStateAsync needs an origin (scheme + host + port), not a full URL.
            string origin = uri.GetLeftPart(UriPartial.Authority);
            if (string.IsNullOrWhiteSpace(origin)) return;

            _ = core.Profile.SetPermissionStateAsync(
                Microsoft.Web.WebView2.Core.CoreWebView2PermissionKind.Microphone,
                origin,
                Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Allow)
                .ContinueWith(t => AppLog.Info(
                    $"Call: pre-granted microphone for {origin}: {(t.IsFaulted ? t.Exception?.Message ?? "failed" : "ok")}"));
            _ = core.Profile.SetPermissionStateAsync(
                Microsoft.Web.WebView2.Core.CoreWebView2PermissionKind.Camera,
                origin,
                Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Allow)
                .ContinueWith(t => AppLog.Info(
                    $"Call: pre-granted camera for {origin}: {(t.IsFaulted ? t.Exception?.Message ?? "failed" : "ok")}"));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Call: could not pre-grant browser permissions: " + ex.Message);
        }
    }

    private IVoiceRecorderWebView CreateVoiceRecorderWebView()
    {
        if (_voiceRecorderBridge is null)
        {
            _voiceWebView = new NativeWebView
            {
                Width = 1,
                Height = 1,
                Opacity = 0,
                IsHitTestVisible = false
            };
            if (OperatingSystem.IsWindows()) AttachVoiceWebView2Permissions(_voiceWebView);
            VoiceRecorderWebViewHost.Content = _voiceWebView;
            _voiceRecorderBridge = new AvaloniaVoiceRecorderWebView(_voiceWebView);
        }
        return _voiceRecorderBridge;
    }

    // Right-click on the player video opens a small custom popup: Loop + playback speed.


    private void PlayerOverlay_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (!ViewModel.PreviewIsVideo) return;
        if (sender is not Control anchor) return;
        OpenPlayerMenu(anchor);
        e.Handled = true;
    }

    // The "Playback speed" button in the player controls opens the same menu.
    private void PlayerSpeedButton_Click(object? sender, RoutedEventArgs e)
    {
        if (!ViewModel.PreviewIsVideo) return;
        if (sender is not Control anchor) return;
        OpenPlayerMenu(anchor);
        e.Handled = true;
    }

    private void OpenPlayerMenu(Control anchor)
    {
        MainViewModel vm = ViewModel;

        var canvas = this.FindControl<Canvas>("PlayerMenuCanvas");
        var shell = this.FindControl<Border>("PlayerMenuCard");
        if (canvas is null || shell is null) return;

        shell.Child = BuildPlayerMenuContent(vm);

        // Place the card right under the player, aligned to the anchor's right edge.
        Point below = anchor.TranslatePoint(
            new Point(anchor.Bounds.Width, anchor.Bounds.Height), canvas)
            ?? new Point(0, 0);
        double x = Math.Max(8, below.X - shell.Width + anchor.Bounds.Width);
        vm.PlayerMenuX = x;
        vm.PlayerMenuY = below.Y + 8;
        vm.IsPlayerMenuOpen = true;
    }

    // Same look as the message actions popup: themed card, border, soft shadow,
    // menu-action rows. Styles for these classes live in App.axaml.
    internal StackPanel BuildPlayerMenuContent(MainViewModel vm)
    {
        var loopIcon = new Material.Icons.Avalonia.MaterialIcon
        {
            Kind = vm.PreviewLoopEnabled ? Material.Icons.MaterialIconKind.Repeat
                : Material.Icons.MaterialIconKind.RepeatOff,
            Width = 15, Height = 15,
        };
        var loopState = new TextBlock
        {
            Text = vm.PreviewLoopEnabled ? "On" : "Off",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var loopRow = new Button
        {
            Classes = { "messageMenuAction" },
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        var loopLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        loopLabel.Children.Add(loopIcon);
        loopLabel.Children.Add(new TextBlock { Text = "Loop", VerticalAlignment = VerticalAlignment.Center });
        var loopPanel = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(loopState, Dock.Right);
        loopPanel.Children.Add(loopState);
        DockPanel.SetDock(loopLabel, Dock.Left);
        loopPanel.Children.Add(loopLabel);
        loopRow.Content = loopPanel;
        loopRow.Click += (_, _) =>
        {
            bool enabled = !vm.PreviewLoopEnabled;
            vm.PreviewLoopEnabled = enabled;
            loopIcon.Kind = enabled ? Material.Icons.MaterialIconKind.Repeat : Material.Icons.MaterialIconKind.RepeatOff;
            loopState.Text = enabled ? "On" : "Off";
        };

        var speedRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(8, 2, 8, 4) };
        foreach (double rate in new[] { 0.75, 1.0, 1.25, 1.5, 2.0 })
        {
            double value = rate;
            string label = value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            var button = new Button
            {
                Classes = { "ghost" },
                Height = 28,
                Padding = new Thickness(7, 0),
                FontSize = 12,
                Content = label + "×",
            };
            if (string.Equals(vm.PreviewSpeedText, label + "×", StringComparison.Ordinal))
            {
                button.FontWeight = FontWeight.SemiBold;
                button.Foreground = (IBrush)(this.Resources["AccentBrush"]
                    ?? new SolidColorBrush(Color.FromRgb(0x3F, 0x7A, 0x5C)));
            }
            button.Click += (_, _) =>
            {
                vm.SetVideoSpeed(label);
                ClosePlayerMenu();
            };
            speedRow.Children.Add(button);
        }

        var panel = new StackPanel();
        panel.Children.Add(loopRow);
        panel.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(8, 2, 8, 4),
            Child = new Border(),
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Playback speed",
            Margin = new Thickness(14, 2, 0, 2),
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
        });
        panel.Children.Add(speedRow);
        var divider = (Border)panel.Children[1];
        divider.Bind(Border.BackgroundProperty, this.GetResourceObservable("BorderBrush"));
        ((TextBlock)panel.Children[2]).Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("FaintBrush"));
        loopState.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("FaintBrush"));
        return panel;
    }

    private void PlayerMenuBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ClosePlayerMenu();
        e.Handled = true;
    }

    private void PlayerMenuCard_PointerPressed(object? sender, PointerPressedEventArgs e)
        => e.Handled = true;

    private void ClosePlayerMenu()
    {
        ViewModel.IsPlayerMenuOpen = false;
    }

    // ---- Theme switching with a radial "ripple" reveal from the toggle button ----

    private bool _themeAnimating;

    private void ThemeToggle_Click(object? sender, RoutedEventArgs e)
    {
        if (_themeAnimating) return;
        if (Content is not Panel root) { ViewModel.DarkTheme = !ViewModel.DarkTheme; return; }

        Visual anchor = sender as Visual ?? root;
        bool toDark = !ViewModel.DarkTheme;
        IBrush overlayBrush = GetThemeBackground(toDark);
        Point center = anchor.TranslatePoint(
            new Point(anchor.Bounds.Width / 2, anchor.Bounds.Height / 2), root)
            ?? new Point(0, 0);
        double maxR = Math.Ceiling(Math.Max(
            Math.Max(center.X, root.Bounds.Width - center.X),
            Math.Max(center.Y, root.Bounds.Height - center.Y))) + 2;

        // ScaleTransform is animated on the ellipse itself (a Visual); scaling is
        // centered via RenderTransformOrigin, positioning via Canvas offsets.
        var ellipse = new global::Avalonia.Controls.Shapes.Ellipse
        {
            Width = maxR * 2,
            Height = maxR * 2,
            Fill = overlayBrush,
            IsHitTestVisible = false,
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RenderTransform = new ScaleTransform(0, 0),
        };
        var overlay = new Canvas { IsHitTestVisible = false, ZIndex = 200 };
        Canvas.SetLeft(ellipse, center.X - maxR);
        Canvas.SetTop(ellipse, center.Y - maxR);
        overlay.Children.Add(ellipse);
        root.Children.Add(overlay);

        var animation = new global::Avalonia.Animation.Animation
        {
            Duration = TimeSpan.FromMilliseconds(500),
            Easing = new global::Avalonia.Animation.Easings.CubicEaseInOut(),
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0.0),
                    Setters =
                    {
                        new Setter(ScaleTransform.ScaleXProperty, 0.0),
                        new Setter(ScaleTransform.ScaleYProperty, 0.0),
                    },
                },
                new KeyFrame
                {
                    Cue = new Cue(1.0),
                    Setters =
                    {
                        new Setter(ScaleTransform.ScaleXProperty, 1.0),
                        new Setter(ScaleTransform.ScaleYProperty, 1.0),
                    },
                },
            },
        };

        _themeAnimating = true;
        _ = animation.RunAsync(ellipse)
            .ContinueWith(_ => Dispatcher.UIThread.Post(() =>
            {
                // The new theme fills everything under the circle: switch and drop it.
                ViewModel.DarkTheme = toDark;
                root.Children.Remove(overlay);
                _themeAnimating = false;
            }));
    }

    // Theme palette BgBrush values from App.axaml (light #F7F7F8, dark #0C0C0E).
    private static IBrush GetThemeBackground(bool dark)
        => new SolidColorBrush(dark ? Color.FromRgb(0x0C, 0x0C, 0x0E) : Color.FromRgb(0xF7, 0xF7, 0xF8));

    // Left click on an inline chat video opens the full player.
    private void InlineVideo_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Visual visual) return;
        if (visual.DataContext is not MainViewModel.MessageViewModel vm || !vm.IsVideo) return;
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        vm.OpenMediaCommand.Execute(null);
        e.Handled = true;
    }

    // ---------- Small UI bridge methods ----------

    public void SetPeerPanelWidth(double width)
        => ShellGrid.ColumnDefinitions[3].Width = new GridLength(width);

    private void MessageBubble_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control control) return;
        if (control.DataContext is not MainViewModel.MessageViewModel message) return;
        if (!e.TryGetPosition(ShellGrid, out global::Avalonia.Point position)) return;
        double width = Math.Max(1, ShellGrid.Bounds.Width);
        double height = Math.Max(1, ShellGrid.Bounds.Height);
        double x = Math.Clamp(position.X, 8, Math.Max(8, width - 248));
        double y = Math.Clamp(position.Y, 8, Math.Max(8, height - 360));
        ViewModel.OpenMessageMenu(message, x, y);
        e.Handled = true;
    }

    private void MessageMenuBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, sender)) return;
        ViewModel.CloseMessageMenu();
        e.Handled = true;
    }

    private void MessageMenuPopup_PointerPressed(object? sender, PointerPressedEventArgs e)
        => e.Handled = true;

    // Fade + grow-in for the message actions popup, like a native context menu.
    private void PlayMessageMenuOpenAnimation()
    {
        Animation animation = new()
        {
            Duration = TimeSpan.FromMilliseconds(140),
            Easing = new global::Avalonia.Animation.Easings.CubicEaseOut(),
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0.0),
                    Setters =
                    {
                        new Setter(Visual.OpacityProperty, 0d),
                        new Setter(ScaleTransform.ScaleXProperty, 0.96d),
                        new Setter(ScaleTransform.ScaleYProperty, 0.96d),
                    },
                },
                new KeyFrame
                {
                    Cue = new Cue(1.0),
                    Setters =
                    {
                        new Setter(Visual.OpacityProperty, 1d),
                        new Setter(ScaleTransform.ScaleXProperty, 1d),
                        new Setter(ScaleTransform.ScaleYProperty, 1d),
                    },
                },
            },
        };
        _ = animation.RunAsync(MessageMenuCard);
    }

    // Wallpaper parallax. The cursor position is polled globally (Win32) once per
    // compositor frame, so the background keeps following the pointer even when it
    // crosses panels, popups or embedded WebViews, and the exponential easing keeps
    // the motion smooth instead of snapping back. RequestAnimationFrame runs on the
    // compositor clock, i.e. at the monitor refresh rate (60/144/240 Hz alike).
    private bool _parallaxLoopActive;
    private IntPtr _parallaxWindowHandle;
    private double _parallaxCurrentX;
    private double _parallaxCurrentY;
    private long _parallaxLastFrame;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [SupportedOSPlatform("windows")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    [SupportedOSPlatform("windows")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT point);

    private void StartParallaxLoop()
    {
        if (_parallaxLoopActive) return;
        _parallaxLoopActive = true;
        _parallaxLastFrame = 0;
        RequestAnimationFrame(OnParallaxFrame);
    }

    private void OnParallaxFrame(TimeSpan timestamp)
    {
        if (DataContext is not MainViewModel vm)
        {
            _parallaxLoopActive = false;
            return;
        }
        if (!vm.HasChatBackground || !vm.ChatBackgroundMotion)
        {
            vm.ChatBackgroundTransform.X = 0;
            vm.ChatBackgroundTransform.Y = 0;
            _parallaxCurrentX = _parallaxCurrentY = 0;
            _parallaxLoopActive = false;
            return;
        }

        double dt = _parallaxLastFrame == 0
            ? 1.0 / 60.0
            : Math.Clamp((timestamp.Ticks - _parallaxLastFrame) / 10_000_000.0, 0.001, 0.05);
        _parallaxLastFrame = timestamp.Ticks;

        double targetX = 0;
        double targetY = 0;
        if (IsActive
            && OperatingSystem.IsWindows()
            && _parallaxWindowHandle != IntPtr.Zero
            && GetCursorPos(out POINT cursor)
            && ScreenToClient(_parallaxWindowHandle, ref cursor))
        {
            double scaling = RenderScaling;
            Point windowPoint = new(cursor.X / scaling, cursor.Y / scaling);
            if (this.TranslatePoint(windowPoint, ConversationSurface) is { } surfacePoint)
            {
                double width = Math.Max(1, ConversationSurface.Bounds.Width);
                double height = Math.Max(1, ConversationSurface.Bounds.Height);
                double nx = Math.Clamp((surfacePoint.X / width - 0.5) * 2, -1, 1);
                double ny = Math.Clamp((surfacePoint.Y / height - 0.5) * 2, -1, 1);
                targetX = -nx * 16;
                targetY = -ny * 12;
            }
        }

        // Exponential smoothing is frame-rate independent: the same feel at 60, 144 or 240 Hz.
        double ease = 1 - Math.Exp(-10 * dt);
        _parallaxCurrentX += (targetX - _parallaxCurrentX) * ease;
        _parallaxCurrentY += (targetY - _parallaxCurrentY) * ease;

        vm.ChatBackgroundTransform.X = _parallaxCurrentX;
        vm.ChatBackgroundTransform.Y = _parallaxCurrentY;
        RequestAnimationFrame(OnParallaxFrame);
    }

    private void SidebarSplitter_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control control) return;
        if (!e.GetCurrentPoint(control).Properties.IsLeftButtonPressed) return;
        _resizingSidebar = true;
        _sidebarStartWidth = ShellGrid.ColumnDefinitions[0].Width.Value;
        _sidebarResizeStartX = e.GetPosition(this).X;
        e.Pointer.Capture(control);
    }

    private void SidebarSplitter_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_resizingSidebar) return;
        double delta = e.GetPosition(this).X - _sidebarResizeStartX;
        double width = Math.Clamp(_sidebarStartWidth + delta, 170, 340);
        ShellGrid.ColumnDefinitions[0].Width = new GridLength(width);
    }

    private void SidebarSplitter_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _resizingSidebar = false;
        e.Pointer.Capture(null);
    }

    public void ScrollToMessagesEnd()
    {
        _stickToBottom = true;
        _scrollToEndPending = true;
        _scrollToEndLayoutSettled = false;
        _scrollToEndAttempts = 0;
        _pendingScrollTarget = null;
        _pendingScrollOffset = null;
        RequestScrollToEnd();
    }

    public void ScrollToMessagesEndIfNear()
    {
        if (_stickToBottom || IsMessagesAtEnd()) ScrollToMessagesEnd();
    }

    public double GetMessagesOffset()
        => MessagesScroll?.Offset.Y ?? 0;

    public void RestoreMessagesOffset(double y)
    {
        _stickToBottom = false;
        _scrollToEndPending = false;
        _scrollToEndLayoutSettled = false;
        _pendingScrollTarget = null;
        _pendingScrollOffset = y;
        TryApplyPendingScroll();
        Dispatcher.UIThread.Post(TryApplyPendingScroll, DispatcherPriority.Loaded);
        Dispatcher.UIThread.Post(TryApplyPendingScroll, DispatcherPriority.Background);
    }

    public void ScrollToMessage(object message)
    {
        _stickToBottom = false;
        _scrollToEndPending = false;
        _scrollToEndLayoutSettled = false;
        _pendingScrollOffset = null;
        _pendingScrollTarget = message;
        TryApplyPendingScroll();
        Dispatcher.UIThread.Post(TryApplyPendingScroll, DispatcherPriority.Loaded);
        Dispatcher.UIThread.Post(TryApplyPendingScroll, DispatcherPriority.Background);
    }

    private void RequestScrollToEnd()
    {
        TryApplyPendingScroll();
        Dispatcher.UIThread.Post(TryApplyPendingScroll, DispatcherPriority.Loaded);
        Dispatcher.UIThread.Post(TryApplyPendingScroll, DispatcherPriority.Background);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_scrollToEndPending) return;
            TryApplyPendingScroll();
        }, DispatcherPriority.Background);
    }

    private void MessagesScroll_LayoutUpdated(object? sender, EventArgs e)
    {
        // A layout pass means the items control has measured/arranged after our
        // render. Only now can a scroll-to-end be considered final.
        _scrollToEndLayoutSettled = true;
        TryApplyPendingScroll();
    }

    private void MessagesScroll_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_applyingPendingScroll || _pendingScrollTarget is not null || _pendingScrollOffset is not null)
            return;

        if (e.OffsetDelta.Y < -0.5)
            _stickToBottom = false;

        if (_stickToBottom && !IsMessagesAtEnd())
        {
            // Content grew after we pinned the bottom (late thumbnails, status rows,
            // cards). Re-pin until the whole last card is visible.
            _scrollToEndPending = true;
            _scrollToEndLayoutSettled = true;
            TryApplyPendingScroll();
        }
        else if (e.OffsetDelta.Y > 0.5 && IsMessagesAtEnd())
        {
            _stickToBottom = true;
        }
    }

    private void MessagesScroll_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y > 0) _stickToBottom = false;
    }

    private void MessagesScroll_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (MessagesScroll is not { } scroll) return;
        // Dragging the vertical scrollbar is a deliberate move away from the bottom.
        Point position = e.GetPosition(scroll);
        if (position.X >= scroll.Bounds.Width - 18 && position.X <= scroll.Bounds.Width)
            _stickToBottom = false;
    }

    private void TryApplyPendingScroll()
    {
        if (_applyingPendingScroll) return;

        if (_pendingScrollTarget is not null && MessagesItemsControl is { } items)
        {
            object target = _pendingScrollTarget;
            _applyingPendingScroll = true;
            try { items.ScrollIntoView(target); }
            finally { _applyingPendingScroll = false; }
            _pendingScrollTarget = null;
            return;
        }

        if (MessagesScroll is not { } scroll) return;
        if (scroll.Extent.Height <= 0 || scroll.Viewport.Height <= 0) return;

        if (_pendingScrollOffset is double offset)
        {
            double maxOffset = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
            double clamped = Math.Clamp(offset, 0, maxOffset);
            if (Math.Abs(scroll.Offset.Y - clamped) > 0.5)
            {
                _applyingPendingScroll = true;
                try { scroll.Offset = new Vector(scroll.Offset.X, clamped); }
                finally { _applyingPendingScroll = false; }
            }
            _pendingScrollOffset = null;
            return;
        }

        if (!_scrollToEndPending) return;

        // Clamp against the real maximum after late content (media cards, thumbnails,
        // bottom margin) has been measured so the last bubble is not cut off.
        _applyingPendingScroll = true;
        try
        {
            // ScrollToEnd uses the ScrollViewer's current scrollable extent. Assigning a
            // huge Offset clamps against a stale extent before late content (media
            // cards, thumbnails, bottom margin) is measured and leaves the last
            // bubble cut off by the composer.
            scroll.ScrollToEnd();
        }
        finally { _applyingPendingScroll = false; }

        // Keep pending until layout has settled AND the last item itself is fully
        // visible. Extent-only bottom detection stops short when a card grows late.
        _scrollToEndAttempts++;
        double distance = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y);
        if (distance <= 2 && IsMessagesAtEnd() && _scrollToEndLayoutSettled && _scrollToEndAttempts >= 3)
            _scrollToEndPending = false;
    }

    /// <summary>True while a scroll-to-end is queued but layout has not settled yet.</summary>
    public bool HasPendingScrollToEnd => _scrollToEndPending;

    /// <summary>True when the app should keep following new messages.</summary>
    public bool IsStickingToBottom => _stickToBottom;

    /// <summary>
    /// A real bottom check: the last realized message container (including its media
    /// card and status row) must be fully inside the viewport, not merely an offset
    /// that matched a stale extent.
    /// </summary>
    public bool IsMessagesAtEnd()
    {
        if (MessagesScroll is not { } scroll || scroll.Viewport.Height <= 0) return true;
        double distance = scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y;

        if (MessagesItemsControl is not { } items || items.Items.Count == 0) return distance <= 2;
        // The offset can be at the old maximum while a late layout pass (media card,
        // thumbnail, bottom margin) has already grown the extent. In that case
        // distance is still <= 2 but the last bubble is clipped, so the realized
        // container is the authoritative end-of-list check.
        if (items.ContainerFromIndex(items.Items.Count - 1) is not Control container) return distance <= 2;

        // Bounds.Right/Bottom are parent-relative; TransformToVisual expects a point
        // in the container's own coordinate space. Using Bounds.Bottom here made the
        // check think every last message was thousands of pixels below the viewport.
        Point? bottom = container.TransformToVisual(scroll)?.Transform(
            new Point(0, container.Bounds.Height));
        if (bottom is null) return distance <= 2;
        return bottom.Value.Y <= scroll.Viewport.Height - 8;
    }

    public bool IsNearMessagesEnd()
    {
        if (MessagesScroll is not { } scroll || scroll.Viewport.Height <= 0) return true;
        if (IsMessagesAtEnd()) return true;
        double distance = scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y;
        return distance <= Math.Max(96, scroll.Viewport.Height * 0.2);
    }

    private void VoiceTrack_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control track) return;
        if (!e.GetCurrentPoint(track).Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(track);
        SeekVoiceTrack(track, e.GetPosition(track));
        e.Handled = true;
    }

    private void VoiceTrack_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Control track || !Equals(e.Pointer.Captured, track)) return;
        if (!e.GetCurrentPoint(track).Properties.IsLeftButtonPressed) return;
        SeekVoiceTrack(track, e.GetPosition(track));
        e.Handled = true;
    }

    private void VoiceTrack_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Control track || !Equals(e.Pointer.Captured, track)) return;
        SeekVoiceTrack(track, e.GetPosition(track));
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void VoiceTrack_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is Control track && track.DataContext is MainViewModel.MessageViewModel message)
            message.SetVoiceTrackWidth(track.Bounds.Width);
    }

    private static void SeekVoiceTrack(Control track, Point position)
    {
        if (track.DataContext is not MainViewModel.MessageViewModel message) return;
        double ratio = track.Bounds.Width > 0
            ? Math.Clamp(position.X / track.Bounds.Width, 0, 1)
            : 0;
        message.SeekVoiceFromRatio(ratio);
    }

    private async void VoiceMic_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control control) return;
        if (!e.GetCurrentPoint(control).Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(control);
        await ViewModel.BeginVoiceRecordingAsync();
    }

    private async void VoiceMic_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        if (!ViewModel.IsRecordingVoice) return;
        await ViewModel.ReleaseVoiceRecordingAsync();
    }

    public void FocusMessageBox()
        => MessageBox?.Focus();

    public void CloseWindowFromViewModel()
        => Close();
}
