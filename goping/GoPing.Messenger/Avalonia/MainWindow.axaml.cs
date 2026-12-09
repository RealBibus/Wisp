using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
using Avalonia.VisualTree;
using GoPing.Models;
using GoPing.Services;

namespace GoPing.Avalonia;

public partial class MainWindow : Window
{
    /// <summary>Right-click on the own screen-share preview chip opens the
    /// share settings popup; a plain left click does nothing.</summary>
    private void ShareChip_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Right && DataContext is MainViewModel vm)
        {
            vm.OpenShareSettings();
            e.Handled = true;
        }
    }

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
    private bool _scrollToMessageEasing;
    private double _scrollToMessageTargetOffset;
    private TimeSpan _scrollToMessageLastFrame;

    /// <summary>Eases the message list to a target offset (pinned-bar jump),
    /// same feel as the web client's smooth scrollIntoView. Driven by animation
    /// frames, so it runs at the monitor's refresh rate, not on a fixed timer.</summary>
    private void StartScrollToMessageEase(double targetOffset)
    {
        CancelScrollToMessageEase();
        _scrollToMessageTargetOffset = targetOffset;
        _scrollToMessageEasing = true;
        _scrollToMessageLastFrame = TimeSpan.Zero;
        RequestAnimationFrame(ScrollToMessageEaseFrame);
    }

    private void ScrollToMessageEaseFrame(TimeSpan time)
    {
        if (!_scrollToMessageEasing || MessagesScroll is not { } scroll)
        {
            CancelScrollToMessageEase();
            return;
        }

        // First frame has no previous timestamp; clamp long hitches (drag, stall).
        double dt = _scrollToMessageLastFrame == TimeSpan.Zero
            ? 1.0 / 60
            : (time - _scrollToMessageLastFrame).TotalSeconds;
        _scrollToMessageLastFrame = time;
        if (dt > 0.25) dt = 0.25;

        double maxOffset = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        double target = Math.Clamp(_scrollToMessageTargetOffset, 0, maxOffset);
        double remaining = target - scroll.Offset.Y;

        // ~2s overall cap, same spirit as the old 120-tick cap.
        if (Math.Abs(remaining) <= 0.5 || time.TotalSeconds > 2)
        {
            if (Math.Abs(remaining) > 0.5)
                scroll.Offset = new Vector(scroll.Offset.X, target);
            CancelScrollToMessageEase();
            return;
        }

        // Frame-rate independent exponential ease-out (0.22 per 1/60s frame ≈ 14/s).
        // No constant floor near the target: a forced step overshoots and jitters.
        double step = remaining * (1 - Math.Exp(-14 * dt));
        scroll.Offset = new Vector(scroll.Offset.X, scroll.Offset.Y + step);
        RequestAnimationFrame(ScrollToMessageEaseFrame);
    }

    private void CancelScrollToMessageEase()
    {
        if (_scrollToMessageEasing)
        {
            _scrollToMessageEasing = false;
            _applyingPendingScroll = false;
        }
    }
    private object? _pendingScrollTarget;
    private double? _pendingScrollOffset;
    private bool _stickToBottom = true;
    private bool _animatingScrollToEnd;
    private TimeSpan _scrollToEndLastFrame;
    private bool _resizingSidebar;
    private double _sidebarStartWidth;
    private double _sidebarResizeStartX;

    public MainWindow(ApiClient api, UserProfile user)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        if (user is null) throw new ArgumentNullException(nameof(user));

        CacheService.ApplyPendingClear();
        _ = MediaImageService.DownloadsDirectory;

        AppLog.Info("Main window: building UI…");
        InitializeComponent();
        AppLog.Info("Main window: UI built.");

        // Right-click on a chat row must open the context menu WITHOUT selecting
        // the chat: swallow the right-button press before ListBox selection sees it.
        ChatList.AddHandler(PointerPressedEvent, ChatList_PointerPressed,
            RoutingStrategies.Tunnel, handledEventsToo: true);

        // Background refreshes reorder the list; while the cursor is over it the
        // reorder is deferred so rows cannot jump out from under a click.
        ChatList.PointerEntered += (_, _) => { if (DataContext is MainViewModel vm) vm.ChatListPointerOverChanged(true); };
        ChatList.PointerExited += (_, _) => { if (DataContext is MainViewModel vm) vm.ChatListPointerOverChanged(false); };

        // Button marks pointer events as handled, so attach on the tunnel route with
        // handledEventsToo to keep hold-to-record reliable on every platform.
        VoiceMic.AddHandler(PointerPressedEvent, VoiceMic_PointerPressed,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        VoiceMic.AddHandler(PointerReleasedEvent, VoiceMic_PointerReleased,
            RoutingStrategies.Tunnel, handledEventsToo: true);

        // The composer TextBox has AcceptsReturn=True: its class handler marks Enter
        // handled before the XAML instance handler can run, so the send-on-Enter
        // handler must be attached with handledEventsToo.
        MessageBox.AddHandler(KeyDownEvent, MessageBox_KeyDown,
            RoutingStrategies.Bubble, handledEventsToo: true);

        // The chat list scrollbar is a standalone control next to the list (its drag
        // hitbox is exactly the visible strip), so it is synced with the list's inner
        // ScrollViewer by hand.
        ChatList.TemplateApplied += OnChatListTemplateApplied;

        // Right-click on the peer card in a call opens the participant volume popup.
        CallPeerCard.PointerPressed += CallPeerCard_PointerPressed;

        // The scrollbar strip doubles as the sidebar resize handle: the thin zone
        // right of the bar resizes the panel when dragged horizontally, while the
        // bar itself is a pure scroll slider (thumb drag only).
        ChatScrollBarStrip.PointerPressed += SidebarSplitter_PointerPressed;
        ChatScrollBarStrip.PointerMoved += SidebarSplitter_PointerMoved;
        ChatScrollBarStrip.PointerReleased += SidebarSplitter_PointerReleased;

        AppLog.Info($"Main window: creating view model… (tid={Environment.CurrentManagedThreadId})");
        DataContext = new MainViewModel(this, _api, user);
        AppLog.Info("Main window: view model created.");
        Dispatcher.UIThread.Post(() => AppLog.Info("Main window: dispatcher responsive after DataContext."),
            DispatcherPriority.Loaded);
        ViewModel.CallWebViewFactory = CreateCallWebView;
        ViewModel.VoiceRecorderWebViewFactory = CreateVoiceRecorderWebView;
        ViewModel.ScreenSourceProvider = EnumerateScreenSources;
        // Looping inline previews pause when the window loses focus (gaming etc.).
        Activated += (_, _) => ViewModel.IsWindowActive = true;
        Deactivated += (_, _) => ViewModel.IsWindowActive = false;
        // Цикл кадров (параллакс) останавливается, когда окно скрыто полностью
        // (свёрнуто/в трей), и запускается заново, когда окно снова видно.
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty || args.Property == IsVisibleProperty)
            {
                if (IsVisible && WindowState != WindowState.Minimized) StartParallaxLoop();
            }
        };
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
            else if (args.PropertyName == nameof(MainViewModel.IsSearchActive))
            {
                UpdateSidebarHeaders();
            }
            else if (args.PropertyName == nameof(MainViewModel.SelectedChat))
            {
                // Picking anything from the search results (chat row or global person)
                // ends the temporary expansion and restores the compact strip.
                OnChatOpenedFromCompactSearch();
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
        AppLog.Info("Main window: services attached.");

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _refreshTimer.Tick += async (_, _) => await ViewModel.RefreshAsync();

        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
        AppLog.Info("Main window: ctor done.");
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext!;

    /// <summary>Poster frame for a video message, or null when unavailable.</summary>
    public Task<Bitmap?> GetVideoPosterAsync(string url) => _videoPosters.GetPosterAsync(url);

    public void ClearPosterCache() => _videoPosters.ClearCache();

    private async void MainWindow_Loaded(object? sender, RoutedEventArgs e)
    {
        Loaded -= MainWindow_Loaded;
        AppLog.Info("Main window: Loaded.");
        try
        {
            // Realtime goes up before the heavier initialization so messages and
            // invites start flowing while chats are still loading.
            ViewModel.StartRealtime();
            await ViewModel.InitializeAsync();
        }
        finally
        {
            _refreshTimer.Start();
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

    private void ChatList_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(ChatList).Properties.IsRightButtonPressed)
            e.Handled = true; // menu opens on release; selection stays untouched
    }

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)    {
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
        if (vm.IsEmojiOpen)
        {
            vm.IsEmojiOpen = false;
            e.Handled = true;
            return;
        }
        if (vm.IsMessageMenuOpen)
        {
            vm.CloseMessageMenu();
            e.Handled = true;
            return;
        }
        if (vm.IsNoticeVisible)
        {
            // Escape нажимает первую кнопку панели (обычно это «отмена»).
            vm.ExecuteFirstNoticeButton();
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
    {
        // No filter chips anymore: search is always combined (chats + global).
    }

    private void ChatSearch_LostFocus(object? sender, RoutedEventArgs e)
    {
    }

    private void MessageBox_KeyDown(object? sender, KeyEventArgs e)
    {
        // Enter sends; Shift+Enter stays a plain newline (handled by the TextBox).
        if (e.Key != Key.Enter || (e.KeyModifiers & KeyModifiers.Shift) != 0) return;
        e.Handled = true;
        ViewModel.SendCommand.Execute(null);
    }

    // ---------- Native dialog helpers used by the view model ----------

    public async Task<string?> PickFileAsync(bool audioOnly, bool mediaOnly = false)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;

        var options = new FilePickerOpenOptions
        {
            Title = audioOnly ? "Choose an audio file" : mediaOnly ? "Choose a photo or video" : "Choose a file",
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
        else if (mediaOnly)
        {
            options.FileTypeFilter = new[]
            {
                new FilePickerFileType("Images")
                {
                    Patterns = new[] { "*.jpg", "*.jpeg", "*.png", "*.gif", "*.webp", "*.bmp" }
                },
                new FilePickerFileType("Videos")
                {
                    Patterns = new[] { "*.mp4", "*.webm", "*.mov", "*.avi", "*.mkv" }
                }
            };
        }
        // No filter at all → every file type is selectable (documents, archives…).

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

        // The WebView2 composition control fails to render video on screen, so
        // call video is shown natively (CallScreenImage). The WebView only runs
        // the WebRTC engine and stays hidden in CallWebViewHost at all times.
        if (ReferenceEquals(CallVideoHost.Content, _callWebView)) CallVideoHost.Content = null;
        if (ReferenceEquals(CallSelfPreviewHost.Content, _callWebView)) CallSelfPreviewHost.Content = null;
        if (ReferenceEquals(CallWebViewHost.Content, _callWebView)) CallWebViewHost.Content = null;

        _callWebView.Width = 1;
        _callWebView.Height = 1;
        _callWebView.Opacity = 0;
        _callWebView.IsHitTestVisible = false;
        CallWebViewHost.Content = _callWebView;
        ApplyCallPageMode();
    }

    public void ShowCallSelfPreview(bool show)
    {
        if (_callWebView is null) return;

        // Same composition limitation as ShowCallVideo: the WebView never
        // becomes visible; it always runs hidden in CallWebViewHost.
        if (ReferenceEquals(CallVideoHost.Content, _callWebView)) CallVideoHost.Content = null;
        if (ReferenceEquals(CallSelfPreviewHost.Content, _callWebView)) CallSelfPreviewHost.Content = null;
        if (ReferenceEquals(CallWebViewHost.Content, _callWebView)) CallWebViewHost.Content = null;

        CallSelfPreviewHost.Width = 1;
        CallSelfPreviewHost.Height = 1;
        CallSelfPreviewHost.Opacity = 0;
        _callWebView.Width = 1;
        _callWebView.Height = 1;
        _callWebView.Opacity = 0;
        _callWebView.IsHitTestVisible = false;
        CallWebViewHost.Content = _callWebView;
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
        var canvas = this.FindControl<Canvas>("PlayerMenuCanvas");
        Point? click = null;
        if (canvas is not null && e.TryGetPosition(canvas, out var pt)) click = pt;
        OpenPlayerMenu(anchor, click);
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

    private void OpenPlayerMenu(Control anchor, Point? clickInCanvas = null)
    {
        MainViewModel vm = ViewModel;

        var canvas = this.FindControl<Canvas>("PlayerMenuCanvas");
        var shell = this.FindControl<Border>("PlayerMenuCard");
        if (canvas is null || shell is null) return;

        shell.Child = BuildPlayerMenuContent(vm);

        // Default: under the player, aligned to the anchor's right edge.
        Point below = anchor.TranslatePoint(
            new Point(anchor.Bounds.Width, anchor.Bounds.Height), canvas)
            ?? new Point(0, 0);
        double x = below.X - shell.Width;
        double y = below.Y + 8;

        // A right-click on the video wins: place the card at the cursor.
        if (clickInCanvas is { } c)
        {
            x = c.X;
            y = c.Y + 4;
        }

        // Clamp against the window client size: the canvas is collapsed until the
        // first open, so its Bounds are 0x0 on the very first right-click.
        x = Math.Clamp(x, 8, Math.Max(8, ClientSize.Width - shell.Width - 8));
        y = Math.Clamp(y, 8, Math.Max(8, ClientSize.Height - 130));
        vm.PlayerMenuX = x;
        vm.PlayerMenuY = y;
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
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            // Right-click elsewhere in the player: close, but let the event through —
            // its release raises ContextRequested and the menu reopens at the new spot.
            return;
        }
        e.Handled = true;
    }

    private void PlayerMenuCard_PointerPressed(object? sender, PointerPressedEventArgs e)
        => e.Handled = true;

    private void ClosePlayerMenu()
    {
        ViewModel.IsPlayerMenuOpen = false;
    }

    // ---- Theme switching: radial ripple reveal from the control that started it ----

    private bool _themeAnimating;

    // The Settings checkbox is the only entry point now: the sidebar toggle button
    // is gone. OneWay-bound, so the checkbox just mirrors the theme and anchors the
    // ripple; the actual flip happens inside the animation below.
    private void ThemeCheckbox_Click(object? sender, RoutedEventArgs e)
        => PlayThemeRipple(sender as Visual);

    private void PlayThemeRipple(Visual? anchor)
    {
        if (_themeAnimating) return;
        if (Content is not Panel root) { ViewModel.DarkTheme = !ViewModel.DarkTheme; return; }

        // Ripple reveal: snapshot the old UI, switch the theme underneath it right
        // away, then open a circular hole from the anchor control — the real, already
        // re-themed interface shows through the hole while the snapshot covers the
        // rest. The change happens inside the animation; no visible snap at the end.
        Visual source = anchor ?? root;
        Point center = source.TranslatePoint(
            new Point(source.Bounds.Width / 2, source.Bounds.Height / 2), root)
            ?? new Point(0, 0);
        double width = Math.Max(1, root.Bounds.Width);
        double height = Math.Max(1, root.Bounds.Height);
        // Euclidean distance to the farthest corner: a circle only covers the whole
        // window when its radius reaches the corner diagonal, not max(dx, dy).
        double maxR = 0;
        foreach (var corner in new[] { (0.0, 0.0), (width, 0.0), (0.0, height), (width, height) })
        {
            double dx = corner.Item1 - center.X;
            double dy = corner.Item2 - center.Y;
            maxR = Math.Max(maxR, Math.Sqrt(dx * dx + dy * dy));
        }
        maxR = Math.Ceiling(maxR) + 2;
        double scaling = TryGetPlatformHandle() is not null ? RenderScaling : 1.0;

        _themeAnimating = true;
        RenderTargetBitmap? snapshot = null;
        try
        {
            snapshot = new RenderTargetBitmap(
                new PixelSize(
                    (int)Math.Ceiling(width * scaling),
                    (int)Math.Ceiling(height * scaling)),
                new Vector(96 * scaling, 96 * scaling));
            snapshot.Render(root);
        }
        catch (Exception ex)
        {
            AppLog.Error("Theme ripple: snapshot failed — " + ex.Message);
            snapshot?.Dispose();
            snapshot = null;
        }

        if (snapshot is null)
        {
            // Fallback: switch without the effect rather than not at all.
            ViewModel.DarkTheme = !ViewModel.DarkTheme;
            _themeAnimating = false;
            return;
        }

        var curtain = new Image
        {
            Source = snapshot,
            Width = width,
            Height = height,
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
            ZIndex = 200,
        };
        root.Children.Add(curtain);
        ViewModel.DarkTheme = !ViewModel.DarkTheme;

        // The clip is REASSIGNED every frame: mutating EllipseGeometry.Rect in
        // place does not invalidate the compositor, which left the curtain fully
        // opaque and produced a hard cut instead of the reveal.
        void UpdateClip(double radius)
        {
            var hole = new EllipseGeometry(new global::Avalonia.Rect(
                center.X - radius, center.Y - radius, 2 * radius, 2 * radius));
            curtain.Clip = new CombinedGeometry
            {
                GeometryCombineMode = GeometryCombineMode.Exclude,
                Geometry1 = new RectangleGeometry(new global::Avalonia.Rect(0, 0, width, height)),
                Geometry2 = hole,
            };
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var duration = TimeSpan.FromMilliseconds(420);
        bool finished = false;
        void Finish()
        {
            if (finished) return;
            finished = true;
            root.Children.Remove(curtain);
            curtain.Clip = null;
            snapshot.Dispose();
            _themeAnimating = false;
        }

        // Frame-synced via the compositor for smoothness; timer as a fallback.
        TopLevel? topLevel = TopLevel.GetTopLevel(root);
        if (topLevel is not null)
        {
            void Frame(TimeSpan _)
            {
                double t = Math.Min(1.0, watch.Elapsed.TotalMilliseconds / duration.TotalMilliseconds);
                double eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2; // CubicEaseInOut
                UpdateClip(eased * maxR);
                if (t >= 1.0) Finish();
                else topLevel.RequestAnimationFrame(Frame);
            }
            topLevel.RequestAnimationFrame(Frame);
        }
        else
        {
            var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            clock.Tick += (_, _) =>
            {
                double t = Math.Min(1.0, watch.Elapsed.TotalMilliseconds / duration.TotalMilliseconds);
                double eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
                UpdateClip(eased * maxR);
                if (t >= 1.0)
                {
                    clock.Stop();
                    Finish();
                }
            };
            clock.Start();
        }
    }

    // Left click on an inline chat video opens the full player.
    private void InlineVideo_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Visual visual) return;
        if (visual.DataContext is not MainViewModel.MessageViewModel vm || !vm.IsVideo) return;
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        // Not downloaded yet (auto-download off): the tap starts the download and
        // the card shows the progress; the preview opens on the next tap.
        if (vm.IsMediaDownloadPending)
        {
            vm.DownloadMediaCommand.Execute(null);
            e.Handled = true;
            return;
        }
        // The card is still showing its loading spinner — nothing to open yet.
        // Older videos stream on open instead of being prefetched, so a null
        // InlineVideoUrl alone must not block the tap.
        if (vm.IsMediaLoading || vm.IsUploading) return;
        vm.OpenMediaCommand.Execute(null);
        e.Handled = true;
    }

    // ---------- Small UI bridge methods ----------

    public void SetPeerPanelWidth(double width)
        => ShellGrid.ColumnDefinitions[3].Width = new GridLength(width);

    private DispatcherTimer? _peerPanelAnimation;
    private System.Diagnostics.Stopwatch? _peerPanelClock;
    private double _peerPanelAnimStart;

    /// <summary>
    /// Slides the peer profile panel in/out of column 3 with an ease-out cubic and
    /// a soft opacity fade. Open shows the panel immediately; close keeps it laid
    /// out until the slide finishes, then hides it.
    /// </summary>
    public void AnimatePeerPanel(bool open)
    {
        double target = open ? 300 : 0;
        Border panel = PeerPanelBorder;

        if (open)
        {
            ViewModel.IsPeerPanelVisible = true;
            panel.IsVisible = true;
            panel.Opacity = 0;
        }

        double start = ShellGrid.ColumnDefinitions[3].Width.Value;
        if (Math.Abs(start - target) < 0.5)
        {
            SetPeerPanelWidth(target);
            panel.Opacity = 1;
            if (!open)
            {
                panel.IsVisible = false;
                ViewModel.IsPeerPanelVisible = false;
            }
            return;
        }

        _peerPanelAnimation?.Stop();
        _peerPanelAnimStart = start;
        _peerPanelClock = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _peerPanelAnimation = timer;
        var duration = TimeSpan.FromMilliseconds(220);
        timer.Tick += (_, _) =>
        {
            if (_peerPanelClock is null) { timer.Stop(); return; }
            double t = Math.Min(1, _peerPanelClock.Elapsed.TotalMilliseconds / duration.TotalMilliseconds);
            double eased = 1 - Math.Pow(1 - t, 3); // ease-out cubic
            double width = _peerPanelAnimStart + (target - _peerPanelAnimStart) * eased;
            ShellGrid.ColumnDefinitions[3].Width = new GridLength(width);
            panel.Opacity = open ? eased : 1 - eased * 0.35;
            if (t >= 1)
            {
                timer.Stop();
                _peerPanelClock = null;
                panel.Opacity = 1;
                if (!open)
                {
                    panel.IsVisible = false;
                    ViewModel.IsPeerPanelVisible = false;
                }
            }
        };
        timer.Start();
    }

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

    private async void MessageMenuCopy_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        ViewModel.MessageMenuTarget?.CopyCommand.Execute(null);
        // Feedback: swap the label to "Copied ✓" for a moment, then close the menu.
        if (btn.Content is StackPanel panel && panel.Children.OfType<TextBlock>().LastOrDefault() is { } label)
        {
            string original = label.Text;
            label.Text = "Copied ✓";
            await Task.Delay(900);
            label.Text = original;
        }
        ViewModel.CloseMessageMenuCommand.Execute(null);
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

        // Скрытое (свёрнутое) окно полностью: кадры не нужны, цикл останавливается
        // и запускается заново при возврате окна на экран.
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            _parallaxLoopActive = false;
            return;
        }

        double frameMs = _parallaxLastFrame == 0
            ? 1000.0
            : (timestamp.Ticks - _parallaxLastFrame) / 10_000.0;

        double dt = Math.Clamp(frameMs / 1000.0, 0.001, 0.05);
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
        // A manual drag is a deliberate resize: cancel any pending snap-back.
        _compactSearchExpanded = false;
        _sidebarStartWidth = ShellGrid.ColumnDefinitions[0].Width.Value;
        _sidebarResizeStartX = e.GetPosition(this).X;
        e.Pointer.Capture(control);
    }

    private void SidebarSplitter_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_resizingSidebar) return;
        double delta = e.GetPosition(this).X - _sidebarResizeStartX;
        // Once the strip is compact, the compact width is the floor: no dragging
        // past it and no rubber-band snap-back afterwards.
        double min = SidebarRoot.Classes.Contains("compact") ? CompactSnapWidth : 64;
        double width = Math.Clamp(_sidebarStartWidth + delta, min, 340);
        ShellGrid.ColumnDefinitions[0].Width = new GridLength(width);
        UpdateSidebarCompact(width);
    }

    /// <summary>Sidebar width below which chat rows collapse to just the avatar.</summary>
    private const double CompactSidebarWidth = 140;

    private void UpdateSidebarCompact(double width)
    {
        ApplyCompactClasses(width < CompactSidebarWidth);
        UpdateSidebarHeaders();
        UpdateChatScrollBar();
    }

    private void ApplyCompactClasses(bool compact)
    {
        if (compact)
        {
            SidebarRoot.Classes.Add("compact");
            ChatList.Classes.Add("compact");
        }
        else
        {
            SidebarRoot.Classes.Remove("compact");
            ChatList.Classes.Remove("compact");
        }
    }

    // ---- Chat list scrollbar sync (standalone bar next to the list) ----

    private ScrollViewer? _chatListScroller;
    private bool _syncingChatScrollBar;

    private void OnChatListTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        _chatListScroller = ChatList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (_chatListScroller is null)
        {
            AppLog.Warn("Chat list: inner ScrollViewer not found for scrollbar sync.");
            return;
        }
        _chatListScroller.ScrollChanged += (_, _) => UpdateChatScrollBar();
        UpdateChatScrollBar();
    }

    private void UpdateChatScrollBar()
    {
        ScrollViewer? scroller = _chatListScroller;
        if (scroller is null) return;

        bool overflow = scroller.Extent.Height > scroller.Viewport.Height + 0.5;
        ChatListScrollBar.IsVisible = overflow;
        if (!overflow) return;

        _syncingChatScrollBar = true;
        try
        {
            ChatListScrollBar.Maximum = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
            ChatListScrollBar.ViewportSize = scroller.Viewport.Height;
            ChatListScrollBar.LargeChange = scroller.Viewport.Height;
            ChatListScrollBar.SmallChange = 48;
            ChatListScrollBar.Value = scroller.Offset.Y;
        }
        finally
        {
            _syncingChatScrollBar = false;
        }
    }

    private void ChatListScrollBar_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        ScrollViewer? scroller = _chatListScroller;
        if (scroller is null || _syncingChatScrollBar) return;
        scroller.Offset = new Point(scroller.Offset.X, e.NewValue);
    }

    /// <summary>The MY CHATS section header only exists in the expanded sidebar while
    /// a search is active; the compact strip hides all labels.</summary>
    private void UpdateSidebarHeaders()
    {
        if (ChatsSectionHeader is null) return;
        ChatsSectionHeader.IsVisible = !SidebarRoot.Classes.Contains("compact") && ViewModel.IsSearchActive;
    }

    private void SidebarSplitter_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _resizingSidebar = false;
        e.Pointer.Capture(null);
        // Snap with a short ease-out instead of stopping mid-state: below the
        // threshold it settles on the compact avatar strip, above it — on a
        // comfortable expanded width.
        double current = ShellGrid.ColumnDefinitions[0].Width.Value;
        double target = current < CompactSidebarWidth ? CompactSnapWidth : Math.Max(current, 170);
        AnimateSidebarWidth(target);
    }

    /// <summary>Width the sidebar settles on when released in compact mode.</summary>
    private const double CompactSnapWidth = 72;

    private DispatcherTimer? _sidebarAnimation;
    private System.Diagnostics.Stopwatch? _sidebarAnimationClock;
    private double _sidebarAnimationStart;

    private void AnimateSidebarWidth(double target)
    {
        double start = ShellGrid.ColumnDefinitions[0].Width.Value;
        if (Math.Abs(start - target) < 0.5)
        {
            ShellGrid.ColumnDefinitions[0].Width = new GridLength(target);
            UpdateSidebarCompact(target);
            return;
        }
        _sidebarAnimation?.Stop();
        _sidebarAnimationStart = start;
        _sidebarAnimationClock = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _sidebarAnimation = timer;
        var duration = TimeSpan.FromMilliseconds(190);
        timer.Tick += (_, _) =>
        {
            if (_sidebarAnimationClock is null) { timer.Stop(); return; }
            double t = Math.Min(1, _sidebarAnimationClock.Elapsed.TotalMilliseconds / duration.TotalMilliseconds);
            double eased = 1 - Math.Pow(1 - t, 3); // ease-out cubic
            double width = _sidebarAnimationStart + (target - _sidebarAnimationStart) * eased;
            ShellGrid.ColumnDefinitions[0].Width = new GridLength(width);
            UpdateSidebarCompact(width);
            if (t >= 1)
            {
                timer.Stop();
                if (_sidebarAnimation == timer) _sidebarAnimation = null;
            }
        };
        timer.Start();
    }

    // Set when the compact search icon expanded the sidebar: the expansion is a
    // temporary search overlay, not a resize, so picking a result undoes it.
    private bool _compactSearchExpanded;

    private void OnChatOpenedFromCompactSearch()
    {
        if (!_compactSearchExpanded) return;
        _compactSearchExpanded = false;
        ViewModel.ChatSearch = string.Empty;
        AnimateSidebarWidth(CompactSnapWidth);
    }

    private void SidebarCompactSearch_Click(object? sender, RoutedEventArgs e)
    {
        _compactSearchExpanded = true;
        AnimateSidebarWidth(226);
        DispatcherTimer.RunOnce(() => SearchBox.Focus(), TimeSpan.FromMilliseconds(220));
    }

    public void ScrollToMessagesEnd()
    {
        CancelScrollToEndAnimation();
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

    /// <summary>
    /// Eases the message list down to the newest message (jump-to-bottom button).
    /// The target offset is recomputed every tick because the extent can still grow
    /// (late media cards), and any user scroll input cancels the ease instantly.
    /// </summary>
    public void ScrollToMessagesEndAnimated()
    {
        CancelScrollToEndAnimation();
        _pendingScrollTarget = null;
        _pendingScrollOffset = null;
        _scrollToEndPending = false;

        if (MessagesScroll is not { } scroll || scroll.Viewport.Height <= 0 || scroll.Extent.Height <= 0)
        {
            ScrollToMessagesEnd();
            return;
        }

        double distance = scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y;
        if (distance <= 1)
        {
            _stickToBottom = true;
            UpdateScrollDownButton();
            return;
        }

        _stickToBottom = true;
        // Suppresses the ScrollChanged stick/re-pin logic while we ease.
        _applyingPendingScroll = true;
        _animatingScrollToEnd = true;
        _scrollToEndLastFrame = TimeSpan.Zero;
        RequestAnimationFrame(ScrollToEndAnimFrame);
    }

    private void ScrollToEndAnimFrame(TimeSpan time)
    {
        if (!_animatingScrollToEnd || MessagesScroll is not { } scroll)
        {
            CancelScrollToEndAnimation();
            return;
        }

        double dt = _scrollToEndLastFrame == TimeSpan.Zero
            ? 1.0 / 60
            : (time - _scrollToEndLastFrame).TotalSeconds;
        _scrollToEndLastFrame = time;
        if (dt > 0.25) dt = 0.25;

        // Recompute the bottom every frame: late content (thumbnails, status rows)
        // can grow the extent mid-animation.
        double maxOffset = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        double remaining = maxOffset - scroll.Offset.Y;

        if (remaining <= 0.5 || time.TotalSeconds > 2)
        {
            if (remaining > 0.5)
                scroll.Offset = new Vector(scroll.Offset.X, maxOffset);
            CancelScrollToEndAnimation();
            _stickToBottom = true;
            UpdateScrollDownButton();
            return;
        }

        // Frame-rate independent exponential ease-out (0.24 per 1/60s frame ≈ 15/s).
        double step = remaining * (1 - Math.Exp(-15 * dt));
        scroll.Offset = new Vector(scroll.Offset.X, Math.Min(maxOffset, scroll.Offset.Y + step));
        RequestAnimationFrame(ScrollToEndAnimFrame);
    }

    private void CancelScrollToEndAnimation()
    {
        if (_animatingScrollToEnd)
        {
            _animatingScrollToEnd = false;
            _applyingPendingScroll = false;
        }
    }

    public double GetMessagesOffset()
        => MessagesScroll?.Offset.Y ?? 0;

    public void RestoreMessagesOffset(double y)
    {
        CancelScrollToEndAnimation();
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
        UpdateScrollDownButton();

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
        CancelScrollToEndAnimation();
        CancelScrollToMessageEase();
        if (e.Delta.Y > 0) _stickToBottom = false;
    }

    private void MessagesScroll_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        CancelScrollToEndAnimation();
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
            _pendingScrollTarget = null;
            _applyingPendingScroll = true;
            try
            {
                // Ease to the message like the web client's smooth scrollIntoView;
                // fall back to an instant ScrollIntoView when unrealized.
                int index = items.Items.IndexOf(target);
                Control? container = index >= 0
                    ? items.ItemContainerGenerator?.ContainerFromIndex(index)
                    : null;
                if (container is not null && MessagesScroll is { } targetScroll
                    && targetScroll.Viewport.Height > 0 && targetScroll.Content is Control content)
                {
                    double top = container.TranslatePoint(new Point(0, 0), content)?.Y ?? 0;
                    double maxOffset = Math.Max(0, targetScroll.Extent.Height - targetScroll.Viewport.Height);
                    double targetOffset = Math.Clamp(
                        top - (targetScroll.Viewport.Height - container.Bounds.Height) / 2,
                        0, maxOffset);
                    StartScrollToMessageEase(targetOffset);
                }
                else
                {
                    items.ScrollIntoView(target);
                    _applyingPendingScroll = false;
                }
            }
            finally
            {
                if (!_scrollToMessageEasing) _applyingPendingScroll = false;
            }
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
    /// <summary>Shows the floating "jump to bottom" button once the user has
    /// scrolled more than a screen away from the newest message.</summary>
    private void UpdateScrollDownButton()
    {
        if (DataContext is not MainViewModel vm) return;
        if (MessagesScroll is not { } scroll || scroll.Viewport.Height <= 0)
        {
            vm.IsScrolledUpFromEnd = false;
            return;
        }
        double distance = scroll.Extent.Height - scroll.Offset.Y - scroll.Viewport.Height;
        vm.IsScrolledUpFromEnd = distance > 300;
    }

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

    private void CallPeerCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed) return;
        if (ViewModel is not null) ViewModel.OpenPeerVolumePanel();
        e.Handled = true;
    }

    private async void VoiceMic_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        if (!ViewModel.IsRecordingVoice) return;
        await ViewModel.ReleaseVoiceRecordingAsync();
    }

    public void FocusMessageBox()
        => MessageBox?.Focus();

    /// <summary>Inserts text at the composer caret (emoji picker) and restores focus.</summary>
    public void InsertIntoComposer(string insert)
    {
        if (MessageBox is null) return;
        string current = MessageBox.Text ?? string.Empty;
        int caret = Math.Clamp(MessageBox.CaretIndex, 0, current.Length);
        MessageBox.Text = current[..caret] + insert + current[caret..];
        MessageBox.CaretIndex = caret + insert.Length;
        MessageBox.Focus();
    }

    public void CloseWindowFromViewModel()
        => Close();
}
