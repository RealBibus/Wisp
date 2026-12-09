using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using GoPing.Models;
using GoPing.Services;
using Material.Icons;
using SkiaSharp;

namespace GoPing.Avalonia;

/// <summary>Кнопка универсальной панели-уведомления.</summary>
public sealed record NoticeButton(string Label, ICommand Command, bool Primary, bool Secondary);

/// <summary>A piece of message text: plain run, @mention or link.</summary>
public sealed record MessageSegment(string Kind, string Text, string Value);

/// <summary>Fetched open-graph info for a link inside a message.</summary>
public sealed record LinkPreviewInfo(string Url, string Host, string Title, string? ThumbnailUrl = null);

/// <summary>
/// Observable state and commands for the native Avalonia main window.
/// All service calls stay here; the window only owns native dialogs and the web view.
/// </summary>
public sealed partial class MainViewModel : INotifyPropertyChanged
{
    private readonly MainWindow _window;
    private readonly ApiClient _api;
    private UserProfile _user;
    private readonly AppSettings _settings;
    private readonly MediaImageService _images = new();
    /// <summary>Thumbnails decode and download one small batch at a time; firing
    /// every photo of a busy chat at once stalls the UI thread and the network.</summary>
    private readonly SemaphoreSlim _thumbnailGate = new(2, 2);
    /// <summary>Full video prefetches are big disk+network jobs: at most two run at
    /// a time, otherwise a video-heavy chat saturates the machine on open.</summary>
    private readonly SemaphoreSlim _videoPrefetchGate = new(2, 2);
    private readonly VoiceAudioCache _voiceCache = new();

    private RealtimeClient? _realtime;
    private CallService? _calls;

    private IReadOnlyList<ChatSummary> _allChats = Array.Empty<ChatSummary>();
    private IReadOnlyList<ChatMessage> _messages = Array.Empty<ChatMessage>();
    private readonly List<ChatMessage> _pendingMessages = new();
    private readonly Dictionary<string, int> _unreadCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _listenedVoices = new(StringComparer.OrdinalIgnoreCase);

    private ChatViewModel? _selectedChat;
    private ChatMessage? _replyingTo;
    private ChatMessage? _editingMessage;
    private ChatMessage? _forwardingMessage;
    private MediaPayload? _activeMedia;
    private string? _activeMediaUrl;

    private string _chatSearch = string.Empty;
    private string _emojiSearch = string.Empty;
    private CancellationTokenSource? _userSearchCts;
    private readonly ObservableCollection<UserSearchResultViewModel> _searchResults = new();
    private string _draftText = string.Empty;
    private string _chatsTitle = "Chats";
    private string _threadTitle = "GoPing";
    private string _threadStatus = string.Empty;
    private string _statusText = string.Empty;
    private string _typingText = string.Empty;
    private string _themeIcon = "☾";
    private bool _darkTheme;
    private bool _hasChat;
    private bool _showEmptyState = true;
    private bool _hasPinned;
    private bool _hasFavorites;
    private bool _isPeerPanelVisible;
    private bool _isProfileOpen;
    private bool _isProfileCardOpen;
    private bool _isStatusMenuOpen;
    private bool _isIdleExpanded;
    private bool _isDndExpanded;
    private bool _isInvisibleExpanded;
    private string _profileNickname = string.Empty;
    private string _profileUsername = string.Empty;
    private string _profileBio = string.Empty;
    private string _profileStatus = string.Empty;
    private bool _profileBusy;
    private bool _isSettingsOpen;
    private bool _isConsoleOpen;
    private bool _isForwardOpen;
    private MessageViewModel? _messageMenuTarget;
    private string _messageMenuView = "main";
    private double _messageMenuX;
    private double _messageMenuY;
    private bool _isEmojiOpen;
    private bool _isPollComposerOpen;
    private bool _isMediaPreviewOpen;
    private bool _isConnectionFailed;
    private bool _isUploading;
    private double _uploadProgress;
    private bool _sendingMessage;
    private bool _refreshing;
    private bool _handlingRealtime;
    private bool _realtimeRefreshChats;
    private bool _realtimeRefreshMessages;
    private bool _realtimeWasDisconnected;
    private string? _realtimeRefreshChatId;
    private string _messageSignature = string.Empty;
    private string _readSignature = string.Empty;
    private string _renderedMessageSignature = string.Empty;
    private int _pendingSequence;

    private IVoiceRecorderWebView? _voiceRecorder;
    private LoopbackAssetServer? _voiceAssetServer;
    private bool _voiceRecorderReady;
    private bool _voiceRecorderInitializing;
    private bool _voiceRecording;
    private bool _voiceHoldActive;
    private bool _voicePlaying;
    private bool _voiceStartPending;
    private string? _activeVoiceMessageId;
    private double _voicePositionSec;
    private double _voiceDurationSec;
    private double _pendingVoiceTime;
    private double _pendingVoiceDuration;
    private static readonly double[] VoiceSpeeds = [1, 1.25, 1.5, 2, 3, 4];
    private readonly DispatcherTimer _voiceProgressTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private TaskCompletionSource<VoiceRecordingResult>? _voiceRecordTcs;
    // Ожидающие WAV-рендеры для движка распознавания: message id -> байты WAV.
    private readonly Dictionary<string, TaskCompletionSource<byte[]>> _transcriptWavRequests =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _voiceRecordTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private DateTime _voiceRecordingStartedAt;
    private DateTime _lastVoiceWaveAt;
    private string _voiceRecordingText = "0:00";
    private bool _isRecordingVoice;
    private readonly ObservableCollection<double> _voiceLevels =
        new(Enumerable.Repeat(4.0, 28));

    private string _peerInitial = "?";
    private string _peerName = string.Empty;
    private string _peerHandle = string.Empty;
    private string _peerBio = string.Empty;
    private string _peerPresence = string.Empty;
    private bool _canStartCall;

    private string _pollQuestion = string.Empty;
    private string _composerContextTitle = string.Empty;
    private string _composerContextText = string.Empty;
    private bool _hasComposerContext;

    private string _selectedEmojiCategory = "Smileys";
    private string _cacheSizeText = "Cache: empty";
    private string _mediaCacheSizeText = string.Empty;
    private string _totalCacheSizeText = string.Empty;
    private string _systemCachePercentText = "0%";
    private string _mediaCachePercentText = "0%";
    private string _clearAllCacheButtonText = "Clear everything";
    private List<GoPing.Controls.DonutSegment> _cacheDonutSegments = new();
    private string _screenCaptureMode = "Auto";
    private string _screenShareQuality = "HD";

    private UpdateInfo? _pendingUpdate;
    private bool _updateBusy;
    private string _updateVersionText = $"Current version: {UpdateService.CurrentVersion}";
    private string _updateStatusText =
        "Updates download automatically when available. Click Install to apply and restart.";
    private string _updateNotesText = string.Empty;
    private string _installButtonText = "Install update";
    private string _updateAvailableTooltip = "Update available";
    private double _updateProgress;
    private bool _isUpdateAvailable;
    private bool _isUpdateInstallVisible;
    private bool _isUpdateProgressVisible;
    private bool _hasUpdateNotes;

    private Bitmap? _myAvatarBitmap;
    private string _myAvatarInitial = "?";

    private Bitmap? _previewBitmap;
    private string _previewCaption = string.Empty;
    private bool _previewIsImage = true;
    private bool _previewIsVideo;
    private bool _previewLoadFailed;
    private string _previewPositionText = "0:00";
    private string _previewDurationText = "0:00";
    private double _previewSeekValue;
    private double _previewVolume = 1;
    private string _previewSpeedText = "1×";
    private double _previewDurationSeconds;
    private NativeVideoPlayer? _videoPlayer;
    private bool _previewIsPlaying;
    private bool _previewLoopEnabled = true;
    private DispatcherTimer? _seekTimer;
    private DispatcherTimer? _previewLoadingSafetyTimer;

    /// <summary>Native LibVLC player for the video preview; frames are rendered by VideoSurface.</summary>
    public NativeVideoPlayer? PreviewPlayer => _videoPlayer;

    public bool PreviewIsPlaying
    {
        get => _previewIsPlaying;
        private set
        {
            if (SetProperty(ref _previewIsPlaying, value))
                OnPropertyChanged(nameof(PreviewPlayPauseIconKind));
        }
    }

    public string PreviewPlayPauseIconKind => PreviewIsPlaying ? "Pause" : "Play";

    /// <summary>Loop toggle shown in the player's right-click menu. Loop is on by default.</summary>
    public bool PreviewLoopEnabled
    {
        get => _previewLoopEnabled;
        set
        {
            if (SetProperty(ref _previewLoopEnabled, value) && _videoPlayer is not null)
                _videoPlayer.Loop = value;
        }
    }

    private string _callPeerName = string.Empty;
    private Bitmap? _callPeerAvatar;
    private string _callStatus = string.Empty;
    private string _callDuration = "0:00";
    private string _callStats = string.Empty;
    private bool _isCallOverlayVisible;
    private bool _isCallVideoVisible;
    private bool _isSelfPreviewVisible;
    private bool _isIncomingCall;
    private bool _isActiveCall;
    private bool _isOutgoingCall;
    private bool _isLocalSpeaking;
    private bool _isRemoteSpeaking;
    private bool _isMuted;
    private bool _isDeafened;
    private bool _isScreenSharing;
    private bool _callEngineReady;
    private TaskCompletionSource<bool>? _permissionTcs;
    private bool _isNoticeVisible;
    private string _noticeTitle = string.Empty;
    private string _noticeBody = string.Empty;
    private MaterialIconKind _noticeIcon = MaterialIconKind.Information;
    private bool _isScreenPickerVisible;
    private bool _isVolumePanelVisible;
    private double _peerCallVolume = 1;
    private ScreenShareItem? _selectedMonitor;
    private ScreenShareItem? _selectedWindow;
    private DateTime? _callConnectedAt;
    private bool _allowDeleteOthers = true;

    /// <summary>Creates the call WebView only when a call is actually started.</summary>
    public Func<global::Avalonia.Controls.NativeWebView>? CallWebViewFactory { get; set; }

    /// <summary>Creates the hidden voice WebView only when recording or playback is used.</summary>
    public Func<IVoiceRecorderWebView>? VoiceRecorderWebViewFactory { get; set; }

    private sealed record VoiceRecordingResult(
        bool Ok, byte[] Bytes, string Mime, int DurationSec, string? Error);

    /// <summary>Provides monitors and windows for the custom share picker.</summary>
    public Func<IReadOnlyList<ScreenShareSource>>? ScreenSourceProvider { get; set; }

    private readonly DispatcherTimer _callDurationTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _presenceTextTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private CancellationTokenSource? _typingResetCts;

    public MainViewModel(MainWindow window, ApiClient api, UserProfile user)
    {
        _window = window;
        _api = api;
        _user = user;
        AppLog.Info($"vm ctor: start (tid={Environment.CurrentManagedThreadId})");
        _settings = AppSettingsStore.Load();
        AppLog.Info("vm ctor: settings loaded");

        _darkTheme = _settings.DarkTheme;
        _themeIcon = _darkTheme ? "☀" : "☾";
        _screenCaptureMode = NormalizeCaptureMode(_settings.ScreenCaptureMode);
        _screenShareQuality = NormalizeQuality(_settings.ScreenShareQuality);
        MineBubbleBrush = BubbleBrush(_darkTheme, true);
        OtherBubbleBrush = BubbleBrush(_darkTheme, false);
        TextBrush = ThemeBrush(_darkTheme, 0xF4, 0xF4, 0xF5, 0x1A, 0x1A, 0x1E);
        BorderAccentBrush = ThemeBrush(_darkTheme, 0x26, 0x26, 0x2B, 0xE6, 0xE6, 0xEA);
        PrimaryBrush = ThemeBrush(_darkTheme, 0xED, 0xED, 0xEF, 0x1A, 0x1A, 0x1E);
        PrimaryForegroundBrush = ThemeBrush(_darkTheme, 0x14, 0x14, 0x17, 0xFF, 0xFF, 0xFF);
        DangerBrush = ThemeBrush(_darkTheme, 0xE8, 0x79, 0x79, 0xC4, 0x3C, 0x3C);
        RefreshEmbedBrushes(_darkTheme);

        ScreenCaptureModes = new[] { "Auto", "WGC", "GDI" };
        ScreenShareQualities = new[] { "720p", "1080p", "1440p" };
        ScreenShareFpsOptions = new[] { 15, 30, 60 };
        InitializeEmojis();
        AppLog.Info("vm ctor: emojis ok");

        SendCommand = new RelayCommand(_ => SendCurrentMessageAsync());
        AttachCommand = new RelayCommand(_ => AttachFileAsync());
        AttachDocumentCommand = new RelayCommand(_ => AttachDocumentAsync());
        ToggleAttachMenuCommand = new RelayCommand(_ => IsAttachMenuOpen = !IsAttachMenuOpen);
        AttachMenuPhotoCommand = new RelayCommand(_ => { IsAttachMenuOpen = false; AttachFileAsync(); });
        AttachMenuDocumentCommand = new RelayCommand(_ => { IsAttachMenuOpen = false; AttachDocumentAsync(); });
        AttachMenuPollCommand = new RelayCommand(_ => { IsAttachMenuOpen = false; TogglePollComposer(); });
        AttachVoiceCommand = new RelayCommand(_ => AttachVoiceAsync());
        CancelVoiceRecordingCommand = new RelayCommand(_ => CancelVoiceRecordingAsync());
        StopVoiceRecordingCommand = new RelayCommand(_ => StopAndSendVoiceAsync());
        CycleVoiceSpeedCommand = new RelayCommand(_ => CycleVoiceSpeed());
        ToggleEmojiCommand = new RelayCommand(_ => ToggleEmoji());
        SelectEmojiCategoryCommand = new RelayCommand(p =>
        {
            if (p is string name && EmojiCategories.Any(c => c.Name == name))
                SelectedEmojiCategory = name;
        });
        TogglePollComposerCommand = new RelayCommand(_ => TogglePollComposer());
        CancelPollCommand = new RelayCommand(_ => CancelPoll());
        CreatePollCommand = new RelayCommand(_ => CreatePollAsync());
        AddPollOptionCommand = new RelayCommand(_ => AddPollOption());
        RemovePollOptionCommand = new RelayCommand(o => RemovePollOption(o));
        ClearComposerCommand = new RelayCommand(_ => ClearComposer());
        ToggleThemeCommand = new RelayCommand(_ => ToggleTheme());
        ClearMediaCacheCommand = new RelayCommand(_ => ClearMediaCache());
        ScrollToBottomCommand = new RelayCommand(_ => _window.ScrollToMessagesEndAnimated());
        UnpinTopPinnedCommand = new RelayCommand(_ =>
        {
            if (PinnedMessages.Count > 0) _ = PinAsync(PinnedMessages[0], pinned: false);
        });
        ClearAppCacheCommand = new RelayCommand(_ => ClearAppCache());
        RestartAppCommand = new RelayCommand(_ => RestartApp());
        CloseRestartPlateCommand = new RelayCommand(_ => IsRestartPlateOpen = false);
        ToggleConsoleCommand = new RelayCommand(_ => IsConsoleOpen = !IsConsoleOpen);
        CloseConsoleCommand = new RelayCommand(_ => IsConsoleOpen = false);
        ClearConsoleCommand = new RelayCommand(_ => { AppLog.Clear(); ConsoleLines.Clear(); });
        CopyConsoleCommand = new RelayCommand(_ => CopyConsole());
        OpenLogFileCommand = new RelayCommand(_ => OpenLogFile());
        OpenSettingsCommand = new RelayCommand(_ => OpenSettings());
        CloseSettingsCommand = new RelayCommand(_ => IsSettingsOpen = false);
        CheckForUpdatesCommand = new RelayCommand(_ => RunUpdateCheckAsync());
        InstallUpdateCommand = new RelayCommand(_ => UpdateInstallButtonAsync());
        TogglePeerPanelCommand = new RelayCommand(_ => TogglePeerPanel());
        ClosePeerPanelCommand = new RelayCommand(_ => ClosePeerPanel());
        StartChatWithFirstResultCommand = new RelayCommand(_ => StartChatWithFirstResult());
        OpenProfileCommand = new RelayCommand(_ => OpenProfile());
        OpenProfileCardCommand = new RelayCommand(_ => IsProfileCardOpen = !IsProfileCardOpen);
        ToggleStatusMenuCommand = new RelayCommand(_ =>
        {
            IsStatusMenuOpen = !IsStatusMenuOpen;
            CollapseStatusSections();
        });
        ExpandStatusCommand = new RelayCommand(o =>
        {
            string which = o as string ?? string.Empty;
            IsIdleExpanded = which == "idle" && !IsIdleExpanded;
            IsDndExpanded = which == "dnd" && !IsDndExpanded;
            IsInvisibleExpanded = which == "invisible" && !IsInvisibleExpanded;
        });
        SetStatusCommand = new RelayCommand(o => SetStatus(o));
        CopyMyIdCommand = new RelayCommand(_ => CopyMyIdAsync());
        CloseProfileCommand = new RelayCommand(_ => CloseProfile());
        SaveProfileCommand = new RelayCommand(_ => SaveProfileAsync());
        RemoveAvatarCommand = new RelayCommand(_ => RemoveAvatarAsync());
        OpenFavoritesCommand = new RelayCommand(_ => OpenFavoritesAsync());
        StartChatWithUserCommand = new RelayCommand(p => StartChatWithUserAsync(p as string));
        RetryConnectionCommand = new RelayCommand(_ => RetryConnection());
        DismissConnectionCommand = new RelayCommand(_ => IsConnectionFailed = false);
        StartCallCommand = new RelayCommand(_ => StartCallAsync());
        AcceptCallCommand = new RelayCommand(_ => AcceptCallAsync());
        RejectCallCommand = new RelayCommand(_ => RejectCallAsync());
        EndCallCommand = new RelayCommand(_ => EndCallAsync());
        ToggleMuteCommand = new RelayCommand(_ => ToggleMuteAsync());
        ToggleDeafenCommand = new RelayCommand(_ => ToggleDeafenAsync());
        ToggleScreenShareCommand = new RelayCommand(_ => ToggleScreenShareAsync());
        // Универсальная панель-уведомление вызывается через ShowNotice / CloseNotice.
        OpenScreenPickerCommand = new RelayCommand(_ => OpenScreenPicker());
        CancelScreenPickerCommand = new RelayCommand(_ => CloseScreenPicker());
        ShareScreenCommand = new RelayCommand(_ => ShareSelectedScreenAsync());
        ChangeShareSourceCommand = new RelayCommand(_ => { IsShareSettingsVisible = false; OpenScreenPicker(); });
        ApplyShareSettingsCommand = new RelayCommand(_ => _ = RestartShareWithSettingsAsync());
        CloseVolumePanelCommand = new RelayCommand(_ => IsVolumePanelVisible = false);
        SignOutCommand = new RelayCommand(_ => SignOutAsync());
        ClearCacheCommand = new RelayCommand(_ => ClearCache());
        ToggleChatPinCommand = new RelayCommand(p => _ = ToggleChatPinAsync(p as ChatViewModel));
        DeleteChatCommand = new RelayCommand(p => ConfirmDeleteChat(p as ChatViewModel));
        CopyChatIdCommand = new RelayCommand(p => _ = CopyChatIdAsync(p as ChatViewModel));
        StartCallFromChatCommand = new RelayCommand(p => _ = StartCallForChatAsync(p as ChatViewModel));
        UploadAvatarCommand = new RelayCommand(_ => UploadAvatarAsync());
        CloseMediaPreviewCommand = new RelayCommand(_ => CloseMediaPreview());
        SaveMediaCommand = new RelayCommand(_ => SaveMediaAsync());
        OpenMediaExternallyCommand = new RelayCommand(_ => OpenMediaExternallyAsync());
        OpenFolderCommand = new RelayCommand(_ => OpenFolderAsync());
        TogglePlayCommand = new RelayCommand(_ => ToggleVideoPlay());
        SetVideoSpeedCommand = new RelayCommand(p => SetVideoSpeed(p));
        CycleSpeedCommand = new RelayCommand(_ => CycleMediaSpeed());
        CancelForwardCommand = new RelayCommand(_ => IsForwardOpen = false);
        CloseMessageMenuCommand = new RelayCommand(_ => CloseMessageMenu());
        CloseEmojiCommand = new RelayCommand(_ => IsEmojiOpen = false);
        OpenMentionCommand = new RelayCommand(p => _ = OpenMentionProfileAsync(p as string));
        OpenLinkCommand = new RelayCommand(p => OpenExternalLink(p as string));
        MessageMenuViewCommand = new RelayCommand(p => SetMessageMenuView(p as string));
        MessageMenuPinCommand = new RelayCommand(p => MenuPinAsync(p as string));
        MessageMenuDeleteCommand = new RelayCommand(p => MenuDeleteAsync(string.Equals(p as string, "all", StringComparison.Ordinal)));
        SelectChatBackgroundCommand = new RelayCommand(p => { if (p is string id && ChatBackground != id) ChatBackground = id; });
        SyncBackgroundSelection();
        AppLog.Info("vm ctor: commands ok");
        TestNotificationCommand = new RelayCommand(_ => TestNotification());
        NotificationService.Style = _settings.NotificationStyle;
        NotificationService.MaxVisible = Math.Clamp(_settings.MaxVisibleNotifications, 1, 5);

        _callDurationTimer.Tick += (_, _) => UpdateCallDuration();
        // «Last seen …» и статусы считаются от текущего времени — без этого тикера
        // текст рендерится один раз при получении данных и замерзает на «just now».
        _presenceTextTimer.Tick += (_, _) => RefreshPresenceTexts();
        _presenceTextTimer.Start();
        RefreshHeroBackground();
        StartGreetingCycle();
        _chatBackgroundBlurTimer.Tick += (_, _) =>
        {
            _chatBackgroundBlurTimer.Stop();
            AppSettingsStore.Save(_settings);
            ReloadChatBackground();
        };
        _chatBackgroundDimSaveTimer.Tick += (_, _) =>
        {
            _chatBackgroundDimSaveTimer.Stop();
            AppSettingsStore.Save(_settings);
        };
        _voiceRecordTimer.Tick += (_, _) =>
        {
            if (!_voiceRecording) return;
            VoiceRecordingText = FormatVoiceDuration((int)(DateTime.UtcNow - _voiceRecordingStartedAt).TotalSeconds);
        };
        _voiceProgressTimer.Tick += (_, _) =>
        {
            _voiceProgressTimer.Stop();
            UpdateVoicePlaybackProgress(_pendingVoiceTime, _pendingVoiceDuration);
        };
        AppLog.Added += OnAppLogAdded;
        AppLog.Info("vm ctor: timers ok");
        foreach (AppLog.Entry entry in AppLog.Snapshot())
            ConsoleLines.Add(entry.Line);
        AppLog.Info("vm ctor: done");
        _ = LoadMyAvatarAsync();
    }

    // ---------- Collections and commands ----------

    public ObservableCollection<ChatViewModel> Chats { get; } = new();
    public ObservableCollection<MessageViewModel> Messages { get; } = new();
    public ObservableCollection<MessageViewModel> PinnedMessages { get; } = new();
    public ObservableCollection<ForwardTargetViewModel> ForwardTargets { get; } = new();
    public ObservableCollection<string> ConsoleLines { get; } = new();
    public ObservableCollection<EmojiItem> Emojis { get; } = new();
    public ObservableCollection<EmojiCategoryChip> EmojiCategories { get; } = new();
    public string EmojiSearch
    {
        get => _emojiSearch;
        set { if (SetProperty(ref _emojiSearch, value)) RefreshEmojis(); }
    }
    public ObservableCollection<ScreenShareItem> Monitors { get; } = new();
    public ObservableCollection<ScreenShareItem> Windows { get; } = new();

    public IReadOnlyList<string> ScreenCaptureModes { get; }
    public IReadOnlyList<string> ScreenShareQualities { get; }
    public IReadOnlyList<int> ScreenShareFpsOptions { get; }

    public Brush MineBubbleBrush { get; private set; }
    public Brush OtherBubbleBrush { get; private set; }
    public Brush AccentBrush { get; private set; } = new SolidColorBrush(Color.FromRgb(0x3F, 0x7A, 0x5C));
    public Brush MutedBrush { get; private set; } = new SolidColorBrush(Color.FromRgb(0x6B, 0x6B, 0x74));
    public Brush TextBrush { get; private set; }
    public Brush BorderAccentBrush { get; private set; }
    public Brush PrimaryBrush { get; private set; }
    public Brush PrimaryForegroundBrush { get; private set; }
    public Brush DangerBrush { get; private set; }

    public ICommand SelectChatBackgroundCommand { get; }
    public ICommand SendCommand { get; }
    public ICommand ScrollToBottomCommand { get; }
    public ICommand UnpinTopPinnedCommand { get; }
    public ICommand AttachCommand { get; }
    public ICommand AttachDocumentCommand { get; }
    public ICommand ToggleAttachMenuCommand { get; }
    public ICommand AttachMenuPhotoCommand { get; }
    public ICommand AttachMenuDocumentCommand { get; }
    public ICommand AttachMenuPollCommand { get; }
    private bool _isAttachMenuOpen;
    /// <summary>True while the composer attach popup (Photo or video / Document / Poll) is open.</summary>
    public bool IsAttachMenuOpen { get => _isAttachMenuOpen; set => SetProperty(ref _isAttachMenuOpen, value); }
    public ICommand AttachVoiceCommand { get; }
    public ICommand CancelVoiceRecordingCommand { get; }
    public ICommand StopVoiceRecordingCommand { get; }
    public ICommand CycleVoiceSpeedCommand { get; }
    public ICommand ToggleEmojiCommand { get; }
    public ICommand SelectEmojiCategoryCommand { get; }
    public ICommand TogglePollComposerCommand { get; }
    public ICommand CancelPollCommand { get; }
    public ICommand CreatePollCommand { get; }
    public ICommand AddPollOptionCommand { get; }
    public ICommand RemovePollOptionCommand { get; }
    public ICommand ClearComposerCommand { get; }
    public ICommand ToggleThemeCommand { get; }
    public ICommand ClearMediaCacheCommand { get; }
    public ICommand ClearAppCacheCommand { get; }
    public ICommand RestartAppCommand { get; }
    public ICommand CloseRestartPlateCommand { get; }
    public ICommand ToggleConsoleCommand { get; }
    public ICommand CloseConsoleCommand { get; }
    public ICommand ClearConsoleCommand { get; }
    public ICommand CopyConsoleCommand { get; }
    public ICommand OpenLogFileCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand CloseSettingsCommand { get; }
    public ICommand CheckForUpdatesCommand { get; }
    public ICommand InstallUpdateCommand { get; }
    public ICommand TogglePeerPanelCommand { get; }
    public ICommand ClosePeerPanelCommand { get; }
    public ICommand OpenProfileCommand { get; }
    public ICommand OpenProfileCardCommand { get; }
    public ICommand ToggleStatusMenuCommand { get; }
    public ICommand ExpandStatusCommand { get; }
    public ICommand SetStatusCommand { get; }
    public ICommand CopyMyIdCommand { get; }
    public ICommand CloseProfileCommand { get; }
    public ICommand SaveProfileCommand { get; }
    public ICommand RemoveAvatarCommand { get; }
    public ICommand OpenFavoritesCommand { get; }
    public ICommand StartChatWithFirstResultCommand { get; }
    public ICommand StartChatWithUserCommand { get; }
    public ICommand RetryConnectionCommand { get; }
    public ICommand DismissConnectionCommand { get; }
    public ICommand StartCallCommand { get; }
    public ICommand AcceptCallCommand { get; }
    public ICommand RejectCallCommand { get; }
    public ICommand EndCallCommand { get; }
    public ICommand ToggleMuteCommand { get; }
    public ICommand ToggleDeafenCommand { get; }
    public ICommand ToggleScreenShareCommand { get; }
    public ICommand OpenScreenPickerCommand { get; }
    public ICommand CancelScreenPickerCommand { get; }
    public ICommand ShareScreenCommand { get; }
    public ICommand ChangeShareSourceCommand { get; }
    public ICommand ApplyShareSettingsCommand { get; }
    public ICommand CloseVolumePanelCommand { get; }
    public ICommand SignOutCommand { get; }
    public ICommand ClearCacheCommand { get; }
    public ICommand ToggleChatPinCommand { get; }
    public ICommand DeleteChatCommand { get; }
    public ICommand CopyChatIdCommand { get; }
    public ICommand StartCallFromChatCommand { get; }
    public ICommand UploadAvatarCommand { get; }
    public ICommand CloseMediaPreviewCommand { get; }
    public ICommand SaveMediaCommand { get; }
    public ICommand OpenMediaExternallyCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand TogglePlayCommand { get; }
    public ICommand SetVideoSpeedCommand { get; }
    public ICommand CycleSpeedCommand { get; }    public ICommand CancelForwardCommand { get; }
    public ICommand CloseMessageMenuCommand { get; }
    public ICommand CloseEmojiCommand { get; }

    public ICommand TestNotificationCommand { get; }
    public ICommand OpenMentionCommand { get; }
    public ICommand OpenLinkCommand { get; }
    public ICommand MessageMenuViewCommand { get; }
    public ICommand MessageMenuPinCommand { get; }
    public ICommand MessageMenuDeleteCommand { get; }

    public UserProfile User => _user;
    /// <summary>True when the profile card should show the bio line.</summary>
    public bool HasMyBio => !string.IsNullOrWhiteSpace(_user.Bio);

    // ---------- Simple state ----------

    public string ChatsTitle { get => _chatsTitle; set => SetProperty(ref _chatsTitle, value); }
    private string _connectionLabel = "connecting…";
    /// <summary>Realtime connection label for the always-visible status pill.</summary>
    public string ConnectionLabel { get => _connectionLabel; set => SetProperty(ref _connectionLabel, value); }
    private bool _isConnectionOk;
    /// <summary>True when the realtime connection is healthy (green pill dot).</summary>
    public bool IsConnectionOk { get => _isConnectionOk; set => SetProperty(ref _isConnectionOk, value); }
    public string ThreadTitle { get => _threadTitle; set => SetProperty(ref _threadTitle, value); }
    public string ThreadStatus { get => _threadStatus; set { if (SetProperty(ref _threadStatus, value)) OnPropertyChanged(nameof(ThreadTyping)); } }
    /// <summary>True while the peer is typing — swaps the header status text for the animated indicator.</summary>
    public bool ThreadTyping => string.Equals(_threadStatus, "typing…", StringComparison.Ordinal);
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
    public string TypingText { get => _typingText; set => SetProperty(ref _typingText, value); }
    public string ThemeIcon { get => _themeIcon; set => SetProperty(ref _themeIcon, value); }
    public bool HasChat { get => _hasChat; set => SetProperty(ref _hasChat, value); }
    public bool ShowEmptyState { get => _showEmptyState; set => SetProperty(ref _showEmptyState, value); }
    public bool HasAnyChats => _allChats.Count > 0;

    // Random time-of-day greeting, fixed for the session (same sets as the web client).
    private static readonly string[][] GreetingBuckets =
    {
        new[] { "Good morning", "Rise and shine" },                  // 5–11
        new[] { "Good afternoon", "What a beautiful day", "Good day" }, // 11–17
        new[] { "Good evening", "A cozy evening to you" },           // 17–22
        new[] { "Good night", "Late evening, huh" },                 // 22–5
    };

    private static readonly string[] GreetingSubtitles =
    {
        "Your chats miss you — one of them has been waiting since yesterday.",
        "Silence here… but not for long, right?",
        "A fresh pack of messages is waiting somewhere in the list.",
        "Somewhere out there, someone is about to type to you.",
        "Pick a chat and make someone’s day.",
        "The best conversations start with a single “hi”.",
    };

    private static string PickRandom(string[] items)
        => items[Random.Shared.Next(items.Length)];

    private string GreetingTitle
    {
        get
        {
            int hour = DateTime.Now.Hour;
            string[] bucket = GreetingBuckets[hour switch { >= 5 and < 11 => 0, >= 11 and < 17 => 1, >= 17 and < 22 => 2, _ => 3 }];
            string name = string.IsNullOrWhiteSpace(_user.Nickname) ? string.Empty : _user.Nickname.Trim();
            return $"{(name.Length > 0 ? $"Hello, {name}!" : "Hello!")} {PickRandom(bucket)}!";
        }
    }

    public string EmptyStateTitle => HasAnyChats ? _greetingTitle : "No chats yet";
    public string EmptyStateText => HasAnyChats ? _greetingText : "Search for a friend above to start a conversation.";

    // Greeting cycle with a decode animation: every 9s the empty-state text
    // reshuffles into the next variant through a random-character scramble,
    // like a decoder (same feel as the web client's ScrambleText).
    private string _greetingTitle = string.Empty;
    private string _greetingText = string.Empty;
    private string _greetingTitleTarget = string.Empty;
    private string _greetingTextTarget = string.Empty;
    private int _greetingCycleIndex;
    private DispatcherTimer? _greetingCycleTimer;
    private bool _greetingScrambling;
    private TimeSpan _greetingScrambleStart;
    private const string ScramblePool = "abcdefghijklmnopqrstuvwxyz0123456789#%&@$*";

    private void StartGreetingCycle()
    {
        NextGreetingVariant();
        _greetingCycleTimer?.Stop();
        _greetingCycleTimer = new DispatcherTimer(
            TimeSpan.FromSeconds(9), DispatcherPriority.Background,
            (_, _) => { if (ShowEmptyState && HasAnyChats) NextGreetingVariant(); });
        _greetingCycleTimer.Start();
    }

    private void NextGreetingVariant()
    {
        _greetingCycleIndex++;
        _greetingTitleTarget = GreetingTitle;
        _greetingTextTarget = PickRandom(GreetingSubtitles);
        StartGreetingScramble();
    }

    private void StartGreetingScramble()
    {
        // Frame-driven: runs on the render loop, so the decode is as smooth as
        // the monitor's refresh rate instead of a fixed 28ms timer.
        _greetingScrambling = true;
        _greetingScrambleStart = TimeSpan.Zero;
        _window.RequestAnimationFrame(GreetingScrambleFrame);
    }

    private void GreetingScrambleFrame(TimeSpan time)
    {
        if (!_greetingScrambling) return;
        if (_greetingScrambleStart == TimeSpan.Zero)
        {
            _greetingScrambleStart = time;
            _window.RequestAnimationFrame(GreetingScrambleFrame);
            return;
        }

        double t = (time - _greetingScrambleStart).TotalSeconds / 0.75;
        if (t >= 1)
        {
            _greetingScrambling = false;
            _greetingTitle = _greetingTitleTarget;
            _greetingText = _greetingTextTarget;
            OnPropertyChanged(nameof(EmptyStateTitle));
            OnPropertyChanged(nameof(EmptyStateText));
            return;
        }

        _greetingTitle = ScrambleInto(_greetingTitle, _greetingTitleTarget, t);
        _greetingText = ScrambleInto(_greetingText, _greetingTextTarget, Math.Min(1, t * 0.85 + 0.1));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateText));
        _window.RequestAnimationFrame(GreetingScrambleFrame);
    }

    /// <summary>Reveals the target left to right; the not-yet-revealed tail is
    /// random characters, so the text "decodes" out of noise.</summary>
    private static string ScrambleInto(string current, string target, double progress)
    {
        int revealed = (int)Math.Floor(target.Length * Math.Clamp(progress, 0, 1));
        var chars = new char[target.Length];
        for (int i = 0; i < target.Length; i++)
        {
            if (i < revealed || target[i] == ' ') chars[i] = target[i];
            else chars[i] = ScramblePool[Random.Shared.Next(ScramblePool.Length)];
        }
        return new string(chars);
    }
    public bool HasPinned { get => _hasPinned; set => SetProperty(ref _hasPinned, value); }
    public bool HasFavorites { get => _hasFavorites; set => SetProperty(ref _hasFavorites, value); }
    /// <summary>Global "people" results show above the chat list while a query is
    /// typed: search always covers both own chats and the directory at once.</summary>
    public bool IsGlobalResultsVisible => !string.IsNullOrWhiteSpace(_chatSearch) && _searchResults.Count > 0;
    /// <summary>True while a query is typed: section headers (GLOBAL / MY CHATS)
    /// only make sense when both result sets are shown.</summary>
    public bool IsSearchActive => !string.IsNullOrWhiteSpace(_chatSearch);
    public bool IsPeerPanelVisible { get => _isPeerPanelVisible; set => SetProperty(ref _isPeerPanelVisible, value); }
    public bool IsProfileOpen { get => _isProfileOpen; set => SetProperty(ref _isProfileOpen, value); }
    /// <summary>True while the small profile card popup (own avatar click) is open.</summary>
    public bool IsProfileCardOpen
    {
        get => _isProfileCardOpen;
        set
        {
            if (SetProperty(ref _isProfileCardOpen, value))
            {
                if (value) RefreshHeroBackground();
                else
                {
                    IsStatusMenuOpen = false;
                    CollapseStatusSections();
                }
            }
        }
    }

    /// <summary>True while the profile card shows the status picker instead of the menu.</summary>
    public bool IsStatusMenuOpen { get => _isStatusMenuOpen; set => SetProperty(ref _isStatusMenuOpen, value); }
    public bool IsIdleExpanded { get => _isIdleExpanded; set => SetProperty(ref _isIdleExpanded, value); }
    public bool IsDndExpanded { get => _isDndExpanded; set => SetProperty(ref _isDndExpanded, value); }
    public bool IsInvisibleExpanded { get => _isInvisibleExpanded; set => SetProperty(ref _isInvisibleExpanded, value); }

    private void CollapseStatusSections()
    {
        IsIdleExpanded = false;
        IsDndExpanded = false;
        IsInvisibleExpanded = false;
    }

    private static readonly IBrush StatusOnlineBrush =
        new SolidColorBrush(Color.FromRgb(0x3D, 0xD6, 0x8C));
    private static readonly IBrush StatusIdleBrush =
        new SolidColorBrush(Color.FromRgb(0xF0, 0xB2, 0x32));
    private static readonly IBrush StatusDndBrush =
        new SolidColorBrush(Color.FromRgb(0xF2, 0x3F, 0x43));
    private static readonly IBrush StatusInvisibleBrush =
        new SolidColorBrush(Color.FromRgb(0x80, 0x84, 0x8E));

    /// <summary>My effective status: manual while it has not expired, otherwise online.</summary>
    public string MyStatus
    {
        get
        {
            string status = _user.Status;
            if (string.IsNullOrEmpty(status)) return "online";
            if (_user.StatusUntil is DateTimeOffset until && until <= DateTimeOffset.Now) return "online";
            return status;
        }
    }

    public string MyStatusLabel => MyStatus switch
    {
        "idle" => "Idle",
        "dnd" => "Do Not Disturb",
        "invisible" => "Invisible",
        _ => "Online"
    };

    public IBrush MyStatusBrush => MyStatus switch
    {
        "idle" => StatusIdleBrush,
        "dnd" => StatusDndBrush,
        "invisible" => StatusInvisibleBrush,
        _ => StatusOnlineBrush
    };
    public string ProfileNickname { get => _profileNickname; set => SetProperty(ref _profileNickname, value); }
    public string ProfileUsername { get => _profileUsername; set => SetProperty(ref _profileUsername, value); }
    public string ProfileBio { get => _profileBio; set => SetProperty(ref _profileBio, value); }
    public string ProfileStatus { get => _profileStatus; set => SetProperty(ref _profileStatus, value); }
    public bool ProfileBusy { get => _profileBusy; set => SetProperty(ref _profileBusy, value); }
    public bool IsSettingsOpen { get => _isSettingsOpen; set => SetProperty(ref _isSettingsOpen, value); }
    public bool IsConsoleOpen { get => _isConsoleOpen; set => SetProperty(ref _isConsoleOpen, value); }
    public bool IsForwardOpen { get => _isForwardOpen; set => SetProperty(ref _isForwardOpen, value); }
    public bool IsEmojiOpen { get => _isEmojiOpen; set => SetProperty(ref _isEmojiOpen, value); }
    public bool IsPollComposerOpen { get => _isPollComposerOpen; set => SetProperty(ref _isPollComposerOpen, value); }
    public bool IsMediaPreviewOpen
    {
        get => _isMediaPreviewOpen;
        set
        {
            if (!SetProperty(ref _isMediaPreviewOpen, value)) return;
            // Message templates bind to their own view model, so push the gate down.
            OnPropertyChanged(nameof(InlinePreviewsEnabled));
            foreach (MessageViewModel message in Messages)
                message.OnPropertyChangedPublic(nameof(MessageViewModel.InlinePreviewsEnabled));
            foreach (MessageViewModel message in PinnedMessages)
                message.OnPropertyChangedPublic(nameof(MessageViewModel.InlinePreviewsEnabled));
        }
    }

    /// <summary>False while the full player is open so inline previews stay silent.</summary>
    public bool InlinePreviewsEnabled => !_isMediaPreviewOpen;

    /// <summary>False while another window has focus (the user is gaming): looping
    /// inline video players pause so the messenger stops eating CPU/GPU.</summary>
    public bool IsWindowActive
    {
        get => _isWindowActive;
        set
        {
            if (_isWindowActive == value) return;
            _isWindowActive = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(InlinePreviewsEnabled));
            foreach (MessageViewModel message in Messages)
                message.OnPropertyChangedPublic(nameof(MessageViewModel.InlinePreviewsEnabled));
            foreach (MessageViewModel message in PinnedMessages)
                message.OnPropertyChangedPublic(nameof(MessageViewModel.InlinePreviewsEnabled));
        }
    }
    private bool _isWindowActive = true;
    public bool IsConnectionFailed { get => _isConnectionFailed; set => SetProperty(ref _isConnectionFailed, value); }
    public bool IsUploading { get => _isUploading; set => SetProperty(ref _isUploading, value); }
    public double UploadProgress { get => _uploadProgress; set => SetProperty(ref _uploadProgress, value); }
    public string PollQuestion { get => _pollQuestion; set => SetProperty(ref _pollQuestion, value); }

    /// <summary>Telegram-style poll composer: one editable row per option.</summary>
    public ObservableCollection<PollOptionInput> PollOptionInputs { get; } = new();

    public bool CanAddPollOption => PollOptionInputs.Count < 10;

    /// <summary>Hint under the option rows, as in Telegram.</summary>
    public string PollOptionsRemainingText => PollOptionInputs.Count >= 10
        ? "Достигнут лимит: 10 вариантов"
        : $"Можно добавить ещё {10 - PollOptionInputs.Count} вариантов ответа.";
    public string ComposerContextTitle { get => _composerContextTitle; set => SetProperty(ref _composerContextTitle, value); }
    public string ComposerContextText { get => _composerContextText; set => SetProperty(ref _composerContextText, value); }
    public bool HasComposerContext { get => _hasComposerContext; set => SetProperty(ref _hasComposerContext, value); }
    public bool IsRecordingVoice { get => _isRecordingVoice; set => SetProperty(ref _isRecordingVoice, value); }
    public string VoiceRecordingText { get => _voiceRecordingText; set => SetProperty(ref _voiceRecordingText, value); }
    public ObservableCollection<double> VoiceLevels => _voiceLevels;
    public string SelectedEmojiCategory { get => _selectedEmojiCategory; set { if (SetProperty(ref _selectedEmojiCategory, value)) RefreshEmojis(); } }
    public string CacheSizeText { get => _cacheSizeText; set => SetProperty(ref _cacheSizeText, value); }
    public string MediaCacheSizeText { get => _mediaCacheSizeText; set => SetProperty(ref _mediaCacheSizeText, value); }
    public string TotalCacheSizeText { get => _totalCacheSizeText; set => SetProperty(ref _totalCacheSizeText, value); }
    public string SystemCachePercentText { get => _systemCachePercentText; set => SetProperty(ref _systemCachePercentText, value); }
    public string MediaCachePercentText { get => _mediaCachePercentText; set => SetProperty(ref _mediaCachePercentText, value); }
    public string ClearAllCacheButtonText { get => _clearAllCacheButtonText; set => SetProperty(ref _clearAllCacheButtonText, value); }
    public List<GoPing.Controls.DonutSegment> CacheDonutSegments { get => _cacheDonutSegments; set => SetProperty(ref _cacheDonutSegments, value); }

    public string UpdateVersionText { get => _updateVersionText; set => SetProperty(ref _updateVersionText, value); }
    public string UpdateStatusText { get => _updateStatusText; set => SetProperty(ref _updateStatusText, value); }
    public string UpdateNotesText { get => _updateNotesText; set => SetProperty(ref _updateNotesText, value); }
    public string InstallButtonText { get => _installButtonText; set => SetProperty(ref _installButtonText, value); }
    public string UpdateAvailableTooltip { get => _updateAvailableTooltip; set => SetProperty(ref _updateAvailableTooltip, value); }
    public double UpdateProgress { get => _updateProgress; set => SetProperty(ref _updateProgress, value); }
    public bool IsUpdateAvailable { get => _isUpdateAvailable; set => SetProperty(ref _isUpdateAvailable, value); }
    public bool IsUpdateInstallVisible { get => _isUpdateInstallVisible; set => SetProperty(ref _isUpdateInstallVisible, value); }
    public bool IsUpdateProgressVisible { get => _isUpdateProgressVisible; set => SetProperty(ref _isUpdateProgressVisible, value); }
    public bool HasUpdateNotes { get => _hasUpdateNotes; set => SetProperty(ref _hasUpdateNotes, value); }
    public bool UpdateBusy { get => _updateBusy; set => SetProperty(ref _updateBusy, value); }
    public bool IsUpdateSupported =>
        OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    public bool UseBetaUpdates
    {
        get => _settings.UseBetaUpdates;
        set
        {
            if (value == _settings.UseBetaUpdates) return;
            _settings.UseBetaUpdates = value;
            AppSettingsStore.Save(_settings);
            OnPropertyChanged();
            AppLog.Info("Beta updates " + (value ? "enabled" : "disabled") + ".");
            if (IsUpdateSupported) _ = RunUpdateCheckAsync();
        }
    }

    // ---------- Cache cleanup and restart ----------

    /// <summary>Restart plate: "cache cleared — restart to finish".</summary>
    public bool IsRestartPlateOpen { get => _isRestartPlateOpen; private set => SetProperty(ref _isRestartPlateOpen, value); }
    private bool _isRestartPlateOpen;
    public string RestartPlateText { get => _restartPlateText; private set => SetProperty(ref _restartPlateText, value); }
    private string _restartPlateText = string.Empty;

    /// <summary>Deletes cached media files (Downloads\GoPing Desktop, sidecar-marked
    /// only) and the in-memory image cache, then rebuilds the chat.</summary>
    private void ClearMediaCache()
    {
        int removed = MediaImageService.ClearCachedFiles();
        _images.ClearInMemory();
        _renderedMessageSignature = string.Empty;
        RenderMessages();
        StatusText = removed > 0
            ? $"Cached media cleared ({removed} files)."
            : "No cached media files to clear.";
        _ = Task.Run(UpdateCacheSizeText);
    }

    /// <summary>Full cache wipe (media files + in-memory caches) and the restart
    /// plate — the app restarts itself and comes back clean.</summary>
    private void ClearAppCache()
    {
        int removed = MediaImageService.ClearCachedFiles();
        _images.ClearInMemory();
        _window.ClearPosterCache();
        RestartPlateText = removed > 0
            ? $"Deleted {removed} cached file{(removed == 1 ? string.Empty : "s")}. Restart the app to finish — it will reopen automatically."
            : "Cache is already empty. Restart the app to finish — it will reopen automatically.";
        IsRestartPlateOpen = true;
    }

    /// <summary>Starts a fresh copy of the app and closes this one.</summary>
    private void RestartApp()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                StatusText = "Restart is not available for this build.";
                return;
            }
            IsRestartPlateOpen = false;
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            _window.Close();
        }
        catch (Exception ex)
        {
            StatusText = "Restart failed: " + ex.Message;
            AppLog.Error("App restart failed: " + ex.Message);
        }
    }

    public bool AutoDownloadMedia
    {
        get => _settings.AutoDownloadMedia;
        set
        {
            if (value == _settings.AutoDownloadMedia) return;
            _settings.AutoDownloadMedia = value;
            AppSettingsStore.Save(_settings);
            OnPropertyChanged();
            AppLog.Info("Auto-download media " + (value ? "enabled" : "disabled") + ".");
            // Rebuild the message list so pending placeholders appear/disappear and
            // enabling the setting kicks off the missing downloads.
            _renderedMessageSignature = string.Empty;
            RenderMessages();
        }
    }
    public Bitmap? MyAvatarBitmap
    {
        get => _myAvatarBitmap;
        set
        {
            if (SetProperty(ref _myAvatarBitmap, value))
            {
                OnPropertyChanged(nameof(HasMyAvatar));
                OnPropertyChanged(nameof(HasNoMyAvatar));
            }
        }
    }
    public string MyAvatarInitial { get => _myAvatarInitial; set => SetProperty(ref _myAvatarInitial, value); }
    public bool HasMyAvatar => _myAvatarBitmap is not null;
    public bool HasNoMyAvatar => _myAvatarBitmap is null;
    /// <summary>True only for a user-uploaded avatar; generated initials cannot be removed.</summary>
    public bool HasUploadedAvatar => !string.IsNullOrWhiteSpace(_user.AvatarUrl);

    public Bitmap? PreviewBitmap
    {
        get => _previewBitmap;
        set => SetProperty(ref _previewBitmap, value);
    }
    public string PreviewCaption { get => _previewCaption; set => SetProperty(ref _previewCaption, value); }
    public bool PreviewIsImage
    {
        get => _previewIsImage;
        set
        {
            if (SetProperty(ref _previewIsImage, value))
            {
                OnPropertyChanged(nameof(PreviewIsNotImage));
                OnPropertyChanged(nameof(PreviewIsFallback));
            }
        }
    }
    public bool PreviewIsNotImage => !_previewIsImage;

    /// <summary>True while the preview media (image download or video open) is loading;
    /// shows a centered spinner and hides the player controls until done.</summary>
    private bool _previewLoading;
    public bool PreviewIsLoading
    {
        get => _previewLoading;
        set
        {
            if (SetProperty(ref _previewLoading, value))
                OnPropertyChanged(nameof(PreviewIsNotLoading));
        }
    }
    public bool PreviewIsNotLoading => !_previewLoading;
    public bool PreviewIsVideo
    {
        get => _previewIsVideo;
        set
        {
            if (SetProperty(ref _previewIsVideo, value))
                OnPropertyChanged(nameof(PreviewIsFallback));
        }
    }
    public bool PreviewIsFallback => _previewLoadFailed || (!_previewIsImage && !_previewIsVideo);
    public string PreviewPositionText { get => _previewPositionText; set => SetProperty(ref _previewPositionText, value); }
    public string PreviewDurationText { get => _previewDurationText; set => SetProperty(ref _previewDurationText, value); }

    /// <summary>
    /// Seek position in 1/1000 of the duration. The slider binds TwoWay: a value
    /// written by the user seeks immediately (live scrubbing); values written by
    /// the player update the backing field only, so playback never fights the drag.
    /// </summary>
    public double PreviewSeekValue
    {
        get => _previewSeekValue;
        set
        {
            if (!SetProperty(ref _previewSeekValue, value)) return;
            if (_videoPlayer is null || _previewDurationSeconds <= 0) return;
            double seconds = value / 1000.0 * _previewDurationSeconds;
            _videoPlayer.SetTimeMs((long)Math.Round(seconds * 1000));
            PreviewPositionText = FormatDuration((int)Math.Round(seconds));
        }
    }
    public double PreviewVolume
    {
        get => _previewVolume;
        set
        {
            // Applied immediately so dragging the slider is audible in real time.
            if (SetProperty(ref _previewVolume, Math.Clamp(value, 0, 1)))
                _videoPlayer?.SetVolumePercent(_previewVolume * 100);
        }
    }
    public string PreviewSpeedText { get => _previewSpeedText; set => SetProperty(ref _previewSpeedText, value); }

    public string CallPeerName
    {
        get => _callPeerName;
        set
        {
            if (!SetProperty(ref _callPeerName, value)) return;
            OnPropertyChanged(nameof(CallPeerInitial));
        }
    }
    /// <summary>First letter shown in the call avatar circle (same rule as chat avatars).</summary>
    public string CallPeerInitial => InitialFor(_callPeerName);
    public Bitmap? CallPeerAvatar
    {
        get => _callPeerAvatar;
        set
        {
            if (!SetProperty(ref _callPeerAvatar, value)) return;
            OnPropertyChanged(nameof(HasCallPeerAvatar));
            OnPropertyChanged(nameof(HasNoCallPeerAvatar));
        }
    }
    public bool HasCallPeerAvatar => _callPeerAvatar is not null;
    public bool HasNoCallPeerAvatar => !HasCallPeerAvatar;
    public string CallStatus { get => _callStatus; set => SetProperty(ref _callStatus, value); }
    public string CallDuration { get => _callDuration; set => SetProperty(ref _callDuration, value); }
    public string CallStats { get => _callStats; set => SetProperty(ref _callStats, value); }
    public bool IsCallOverlayVisible { get => _isCallOverlayVisible; set => SetProperty(ref _isCallOverlayVisible, value); }
    public bool IsCallVideoVisible { get => _isCallVideoVisible; set => SetProperty(ref _isCallVideoVisible, value); }
    public bool IsSelfPreviewVisible { get => _isSelfPreviewVisible; set => SetProperty(ref _isSelfPreviewVisible, value); }
    public bool IsIncomingCall { get => _isIncomingCall; private set { if (SetProperty(ref _isIncomingCall, value)) OnPropertyChanged(nameof(IsCallActionBarVisible)); } }
    public bool IsActiveCall { get => _isActiveCall; private set { if (SetProperty(ref _isActiveCall, value)) OnPropertyChanged(nameof(IsCallActionBarVisible)); } }
    public bool IsOutgoingCall { get => _isOutgoingCall; private set { if (SetProperty(ref _isOutgoingCall, value)) OnPropertyChanged(nameof(IsCallActionBarVisible)); } }
    public bool IsCallActionBarVisible => IsActiveCall || IsOutgoingCall;
    public bool IsLocalSpeaking { get => _isLocalSpeaking; set => SetProperty(ref _isLocalSpeaking, value); }
    public bool IsRemoteSpeaking { get => _isRemoteSpeaking; set => SetProperty(ref _isRemoteSpeaking, value); }
    public bool IsMuted { get => _isMuted; set => SetProperty(ref _isMuted, value); }
    public bool IsDeafened { get => _isDeafened; set => SetProperty(ref _isDeafened, value); }
    public bool IsScreenSharing
    {
        get => _isScreenSharing;
        set
        {
            if (SetProperty(ref _isScreenSharing, value))
            {
                OnPropertyChanged(nameof(IsViewingRemoteScreen));
                OnPropertyChanged(nameof(IsSelfSharePreviewVisible));
            }
        }
    }
    public bool CallEngineReady { get => _callEngineReady; set => SetProperty(ref _callEngineReady, value); }
    public bool IsNoticeVisible { get => _isNoticeVisible; set => SetProperty(ref _isNoticeVisible, value); }
    public string NoticeTitle { get => _noticeTitle; set => SetProperty(ref _noticeTitle, value); }
    public string NoticeBody { get => _noticeBody; set => SetProperty(ref _noticeBody, value); }
    public MaterialIconKind NoticeIcon { get => _noticeIcon; set => SetProperty(ref _noticeIcon, value); }
    public ObservableCollection<NoticeButton> NoticeButtons { get; } = new();
    public bool IsScreenPickerVisible { get => _isScreenPickerVisible; set => SetProperty(ref _isScreenPickerVisible, value); }
    public bool IsShareSettingsVisible { get => _isShareSettingsVisible; set => SetProperty(ref _isShareSettingsVisible, value); }

    private int _shareFpsAtOpen;
    private string _shareQualityAtOpen = "";

    /// <summary>Opens the share popup (right-click on the preview chip) and
    /// remembers the settings it was opened with: Refresh stays disabled until
    /// something is actually changed.</summary>
    public void OpenShareSettings()
    {
        if (!IsScreenSharing) return;
        _shareFpsAtOpen = ScreenShareFps;
        _shareQualityAtOpen = ScreenShareQuality;
        IsShareSettingsVisible = true;
        OnPropertyChanged(nameof(CanApplyShareSettings));
    }

    /// <summary>Refresh applies only real changes, not a re-open of the popup.</summary>
    public bool CanApplyShareSettings =>
        IsScreenSharing
        && (ScreenShareFps != _shareFpsAtOpen
            || !string.Equals(ScreenShareQuality, _shareQualityAtOpen, StringComparison.OrdinalIgnoreCase));
    public bool IsVolumePanelVisible { get => _isVolumePanelVisible; set => SetProperty(ref _isVolumePanelVisible, value); }

    /// <summary>Opens the peer volume popup (right-click on the peer in a call).</summary>
    public void OpenPeerVolumePanel() => IsVolumePanelVisible = true;

    public double PeerCallVolume
    {
        get => _peerCallVolume;
        set
        {
            if (!SetProperty(ref _peerCallVolume, Math.Clamp(value, 0, 4))) return;
            _ = ApplyPeerCallVolumeAsync();
        }
    }
    public string PeerCallVolumeText => Math.Round(_peerCallVolume * 100).ToString(CultureInfo.InvariantCulture) + "%";

    public ScreenShareItem? SelectedMonitor
    {
        get => _selectedMonitor;
        set
        {
            if (!SetProperty(ref _selectedMonitor, value)) return;
            if (value is not null) SelectedWindow = null;
            OnPropertyChanged(nameof(CanShareSelectedScreen));
        }
    }
    public ScreenShareItem? SelectedWindow
    {
        get => _selectedWindow;
        set
        {
            if (!SetProperty(ref _selectedWindow, value)) return;
            if (value is not null) SelectedMonitor = null;
            OnPropertyChanged(nameof(CanShareSelectedScreen));
        }
    }
    public bool CanShareSelectedScreen => SelectedMonitor is not null || SelectedWindow is not null;
    public bool HasScreenSources => Monitors.Count > 0 || Windows.Count > 0;
    public int ScreenShareFps
    {
        get => _settings.ScreenShareFps;
        set
        {
            int fps = Math.Clamp(value, 10, 120);
            if (_settings.ScreenShareFps == fps) return;
            _settings.ScreenShareFps = fps;
            if (_calls is not null) _calls.ScreenShareFps = fps;
            AppSettingsStore.Save(_settings);
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanApplyShareSettings));
        }
    }

    public string PeerInitial { get => _peerInitial; set => SetProperty(ref _peerInitial, value); }
    public string PeerName { get => _peerName; set => SetProperty(ref _peerName, value); }
    public string PeerHandle { get => _peerHandle; set => SetProperty(ref _peerHandle, value); }
    public string PeerBio { get => _peerBio; set => SetProperty(ref _peerBio, value); }
    public string PeerPresence { get => _peerPresence; set => SetProperty(ref _peerPresence, value); }
    public bool CanStartCall { get => _canStartCall; set => SetProperty(ref _canStartCall, value); }

    public bool DarkTheme
    {
        get => _darkTheme;
        set
        {
            if (!SetProperty(ref _darkTheme, value)) return;
            _settings.DarkTheme = value;
            AppSettingsStore.Save(_settings);
            ThemeIcon = value ? "☀" : "☾";
            MineBubbleBrush = BubbleBrush(value, true);
            OtherBubbleBrush = BubbleBrush(value, false);
            AccentBrush = ThemeBrush(value, 0x5B, 0x9A, 0x74, 0x3F, 0x7A, 0x5C);
            MutedBrush = ThemeBrush(value, 0x9B, 0x9B, 0xA3, 0x6B, 0x6B, 0x74);
            TextBrush = ThemeBrush(value, 0xF4, 0xF4, 0xF5, 0x1A, 0x1A, 0x1E);
            BorderAccentBrush = ThemeBrush(value, 0x26, 0x26, 0x2B, 0xE6, 0xE6, 0xEA);
            PrimaryBrush = ThemeBrush(value, 0xED, 0xED, 0xEF, 0x1A, 0x1A, 0x1E);
            PrimaryForegroundBrush = ThemeBrush(value, 0x14, 0x14, 0x17, 0xFF, 0xFF, 0xFF);
            DangerBrush = ThemeBrush(value, 0xE8, 0x79, 0x79, 0xC4, 0x3C, 0x3C);
            RefreshEmbedBrushes(value);
            global::GoPing.App.ApplyTheme(value);
            RefreshBubbleBrushes();
            foreach (ChatViewModel chat in Chats) chat.RefreshTheme();
        }
    }

    public IReadOnlyList<string> ChatBackgrounds { get; } = new[] { "None", "black", "black-gradient", "white", "white-gradient" };

    public sealed class ChatBackgroundOption : INotifyPropertyChanged
    {
        public ChatBackgroundOption(string id, string label)
        {
            Id = id;
            Label = label;
        }

        public string Id { get; }
        public string Label { get; }

        /// <summary>Animated (webm) wallpapers get a play badge on the tile.</summary>
        public bool IsAnimated => Id.EndsWith("-video", StringComparison.OrdinalIgnoreCase);

        private IBrush? _preview;
        private bool _previewStarted;

        /// <summary>Tile preview, decoded lazily on a background thread: loading all
        /// previews eagerly at startup held ~175 MB of full-res bitmaps and froze
        /// the settings scroll while every texture hit the GPU.</summary>
        public IBrush? Preview
        {
            get
            {
                if (_preview is null && !_previewStarted)
                {
                    _previewStarted = true;
                    _ = LoadPreviewAsync();
                }
                return _preview;
            }
        }

        private async Task LoadPreviewAsync()
        {
            IBrush? brush = await LoadThumbnailBrushAsync(Id).ConfigureAwait(true);
            if (brush is null) return;
            _preview = brush;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Preview)));
        }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IBrush> BackgroundBrushCache = new();

    // Full-res brushes for the active chat wallpaper only.
    private static string BackgroundPath(string id)
        => Path.Combine(AppContext.BaseDirectory, "Assets", "backgrounds", $"messenger-bg-{id}.png");

    private static IBrush? LoadBackgroundBrush(string id, int blurAmount = 0, bool fill = true)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        blurAmount = Math.Clamp(blurAmount, 0, 40);
        string key = $"{id}|{blurAmount}|{(fill ? "fill" : "fit")}";
        try
        {
            if (BackgroundBrushCache.TryGetValue(key, out IBrush? cached)) return cached;
            string path = BackgroundPath(id);
            if (!File.Exists(path)) return null;
            Bitmap bitmap = blurAmount > 0
                ? BlurBitmap(path, blurAmount) ?? new Bitmap(path)
                : new Bitmap(path);
            IBrush brush = new ImageBrush(bitmap)
            {
                Stretch = fill ? Stretch.UniformToFill : Stretch.Uniform
            };
            if (BackgroundBrushCache.Count > 10) BackgroundBrushCache.Clear();
            BackgroundBrushCache[key] = brush;
            return brush;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Decodes a wallpaper downscaled to tile size (~2x the 106x72 preview)
    /// so the settings list never holds full-res textures: 17 eager 1600x1600
    /// bitmaps were ~175 MB of pixel data and froze scrolling on GPU upload.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IBrush> ThumbnailBrushCache = new();
    private static readonly SemaphoreSlim ThumbnailDecodeGate = new(1, 1);

    /// <summary>Animated wallpapers show their static poster frame on the tile:
    /// id "particles-video" previews "messenger-bg-particles-poster.png".</summary>
    private static string PreviewIdFor(string id)
        => id.EndsWith("-video", StringComparison.OrdinalIgnoreCase)
            ? string.Concat(id.AsSpan(0, id.Length - "-video".Length), "-poster")
            : id;

    private static async Task<IBrush?> LoadThumbnailBrushAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (ThumbnailBrushCache.TryGetValue(id, out IBrush? cached)) return cached;
        string path = BackgroundPath(PreviewIdFor(id));
        if (!File.Exists(path)) return null;
        // One decode at a time: keeps the transient full-decode spike small and
        // lets tiles fill in progressively instead of stalling the UI at once.
        await ThumbnailDecodeGate.WaitAsync().ConfigureAwait(true);
        try
        {
            if (ThumbnailBrushCache.TryGetValue(id, out cached)) return cached;
            byte[]? png = await Task.Run(() => DecodeThumbnailPng(path)).ConfigureAwait(true);
            if (png is null) return null;
            // Avalonia bitmaps are thread-affine: build the brush on the UI thread.
            IBrush? brush = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                using MemoryStream stream = new(png);
                return (IBrush)new ImageBrush(new Bitmap(stream)) { Stretch = Stretch.UniformToFill };
            });
            ThumbnailBrushCache[id] = brush;
            return brush;
        }
        finally
        {
            ThumbnailDecodeGate.Release();
        }
    }

    private static byte[]? DecodeThumbnailPng(string path)
    {
        try
        {
            using SKBitmap? source = SKBitmap.Decode(path);
            if (source is null) return null;
            int width = 224;
            int height = Math.Max(1, source.Height * width / Math.Max(1, source.Width));
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using SKBitmap? scaled = source.Resize(info, SKFilterQuality.Medium);
            using SKImage? image = SKImage.FromBitmap(scaled ?? source);
            using SKData? data = image?.Encode(SKEncodedImageFormat.Png, 90);
            return data?.ToArray();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Pre-blurs the wallpaper once so the brush stays cheap to paint.</summary>
    private static Bitmap? BlurBitmap(string path, float sigma)
    {
        try
        {
            using SKBitmap? source = SKBitmap.Decode(path);
            if (source is null) return null;
            var info = new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using SKSurface? surface = SKSurface.Create(info);
            if (surface is null) return null;
            SKCanvas canvas = surface.Canvas;
            canvas.Clear(SKColors.Black);
            // Slight overscan hides the soft transparent edge produced by the blur.
            canvas.Scale(1.12f, 1.12f, source.Width / 2f, source.Height / 2f);
            using var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma) };
            canvas.DrawBitmap(source, 0, 0, paint);
            using SKImage? image = surface.Snapshot();
            using SKData? data = image.Encode(SKEncodedImageFormat.Png, 92);
            if (data is null) return null;
            using var stream = new MemoryStream(data.ToArray());
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    public IReadOnlyList<ChatBackgroundOption> ChatBackgroundOptions { get; } = new[]
    {
        // Previews are lazy: each tile decodes a small thumbnail the first time
        // the settings panel realizes it, not a full-res brush at startup.
        new ChatBackgroundOption("None", "None"),
        new ChatBackgroundOption("black", "Black"),
        new ChatBackgroundOption("black-gradient", "Black gradient"),
        new ChatBackgroundOption("white", "White"),
        new ChatBackgroundOption("white-gradient", "White gradient"),
        new ChatBackgroundOption("aurora", "Aurora"),
        new ChatBackgroundOption("bokeh", "Bokeh"),
        new ChatBackgroundOption("dots", "Dots"),
        new ChatBackgroundOption("grainy", "Grainy"),
        new ChatBackgroundOption("hex", "Hex"),
        new ChatBackgroundOption("lowpoly", "Low poly"),
        new ChatBackgroundOption("mesh", "Mesh"),
        new ChatBackgroundOption("nebula", "Nebula"),
        new ChatBackgroundOption("rings", "Rings"),
        new ChatBackgroundOption("topo", "Topo"),
        // Animated wallpapers: the tile shows a static frame (messenger-bg-{name}-poster.png);
        // the chat surface plays the looping webm through a VideoSurface.
        new ChatBackgroundOption("particles-video", "Particles"),
        new ChatBackgroundOption("aurora-video", "Aurora"),
        new ChatBackgroundOption("orbits-video", "Orbits"),
    };

    /// <summary>Ids ending in -video are looping webm wallpapers, not image brushes.</summary>
    public static bool IsVideoBackgroundId(string id)
        => !string.IsNullOrWhiteSpace(id) && id.EndsWith("-video", StringComparison.OrdinalIgnoreCase);

    private static string BackgroundVideoPath(string id)
        => Path.Combine(AppContext.BaseDirectory, "Assets", "backgrounds", "video",
            $"messenger-bg-{id.Substring(0, id.Length - "-video".Length)}.webm");

    public string? ChatBackgroundVideoPath
        => IsVideoBackgroundId(ChatBackground) ? BackgroundVideoPath(ChatBackground) : null;

    public bool HasChatBackgroundVideo => ChatBackgroundVideoPath is not null;

    private IBrush? _chatBackgroundBrush;
    private bool _chatBackgroundLoaded;
    private readonly DispatcherTimer _chatBackgroundBlurTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    // Dragging the Dim slider fires dozens of changes; persist once it settles.
    private readonly DispatcherTimer _chatBackgroundDimSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    public TranslateTransform ChatBackgroundTransform { get; } = new();

    public string ChatBackground
    {
        get => string.IsNullOrEmpty(_settings.ChatBackground) ? "None" : _settings.ChatBackground;
        set
        {
            string v = string.IsNullOrWhiteSpace(value) || value == "None" ? string.Empty : value;
            _settings.ChatBackground = v;
            AppSettingsStore.Save(_settings);
            _chatBackgroundLoaded = false;
            SyncBackgroundSelection();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChatBackgroundBrush));
            OnPropertyChanged(nameof(HasChatBackground));
            OnPropertyChanged(nameof(ChatBackgroundVideoPath));
            OnPropertyChanged(nameof(HasChatBackgroundVideo));
        }
    }

    public bool HasChatBackground => !string.IsNullOrWhiteSpace(_settings.ChatBackground);

    /// <summary>Profile-card hero phase (the sky image with the avatar): follows
    /// the time of day — morning, day, evening, night. Same images as the web.</summary>
    private void RefreshHeroBackground()
    {
        int hour = DateTime.Now.Hour;
        bool morning = hour >= 5 && hour < 11;
        bool day = hour >= 11 && hour < 17;
        bool evening = hour >= 17 && hour < 22;
        if (IsHeroMorning == morning && IsHeroDay == day && IsHeroEvening == evening) return;
        IsHeroMorning = morning;
        IsHeroDay = day;
        IsHeroEvening = evening;
        IsHeroNight = !morning && !day && !evening;
        OnPropertyChanged(nameof(IsHeroMorning));
        OnPropertyChanged(nameof(IsHeroDay));
        OnPropertyChanged(nameof(IsHeroEvening));
        OnPropertyChanged(nameof(IsHeroNight));
    }

    /// <summary>Hero phase flags: pick the sun/moon scene matching the gradient.</summary>
    public bool IsHeroMorning { get; private set; }
    public bool IsHeroDay { get; private set; } = true;
    public bool IsHeroEvening { get; private set; }
    public bool IsHeroNight { get; private set; }

    private void SyncBackgroundSelection()
    {
        string current = _settings.ChatBackground;
        foreach (ChatBackgroundOption option in ChatBackgroundOptions)
        {
            string id = option.Id == "None" ? string.Empty : option.Id;
            option.IsSelected = string.Equals(id, current, StringComparison.OrdinalIgnoreCase);
        }
    }

    public double ChatBackgroundDim
    {
        get => _settings.ChatBackgroundDim;
        set
        {
            double v = Math.Clamp(value, 0, 0.8);
            if (Math.Abs(v - _settings.ChatBackgroundDim) < 0.001) return;
            _settings.ChatBackgroundDim = v;
            _chatBackgroundDimSaveTimer.Stop();
            _chatBackgroundDimSaveTimer.Start();
            OnPropertyChanged();
        }
    }

    public bool ChatBackgroundBlur
    {
        get => _settings.ChatBackgroundBlurAmount > 0;
        set
        {
            int amount = value ? Math.Max(18, _settings.ChatBackgroundBlurAmount) : 0;
            if (amount == _settings.ChatBackgroundBlurAmount) return;
            _settings.ChatBackgroundBlurAmount = amount;
            AppSettingsStore.Save(_settings);
            _chatBackgroundBlurTimer.Stop();
            _chatBackgroundBlurTimer.Start();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChatBackgroundBlurAmount));
        }
    }

    public int ChatBackgroundBlurAmount
    {
        get => Math.Clamp(_settings.ChatBackgroundBlurAmount, 0, 40);
        set
        {
            int amount = Math.Clamp(value, 0, 40);
            if (amount == _settings.ChatBackgroundBlurAmount) return;
            _settings.ChatBackgroundBlurAmount = amount;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChatBackgroundBlur));
            // Re-blurring the wallpaper is expensive: debounce it so dragging the
            // slider stays smooth, and persist once the dragging settles.
            _chatBackgroundBlurTimer.Stop();
            _chatBackgroundBlurTimer.Start();
        }
    }

    public bool ChatBackgroundMotion
    {
        get => _settings.ChatBackgroundMotion;
        set
        {
            if (_settings.ChatBackgroundMotion == value) return;
            _settings.ChatBackgroundMotion = value;
            AppSettingsStore.Save(_settings);
            if (!value)
            {
                ChatBackgroundTransform.X = 0;
                ChatBackgroundTransform.Y = 0;
            }
            OnPropertyChanged();
        }
    }

    private void ReloadChatBackground()
    {
        _chatBackgroundLoaded = false;
        OnPropertyChanged(nameof(ChatBackgroundBrush));
    }

    public IBrush? ChatBackgroundBrush
    {
        get
        {
            if (_chatBackgroundLoaded) return _chatBackgroundBrush;
            _chatBackgroundLoaded = true;
            _chatBackgroundBrush = null;
            string name = _settings.ChatBackground;
            if (string.IsNullOrWhiteSpace(name) || IsVideoBackgroundId(name)) return null;
            _chatBackgroundBrush = LoadBackgroundBrush(name, _settings.ChatBackgroundBlurAmount, fill: true);
            return _chatBackgroundBrush;
        }
    }

    public bool RaiseOnIncomingCall
    {
        get => _settings.RaiseWindowOnIncomingCall;
        set { if (value == _settings.RaiseWindowOnIncomingCall) return; _settings.RaiseWindowOnIncomingCall = value; AppSettingsStore.Save(_settings); OnPropertyChanged(); }
    }

    public bool ShowMessageNotifications
    {
        get => _settings.ShowMessageNotifications;
        set { if (value == _settings.ShowMessageNotifications) return; _settings.ShowMessageNotifications = value; AppSettingsStore.Save(_settings); OnPropertyChanged(); }
    }

    public bool NativeNotifications
    {
        get => _settings.NativeNotifications;
        set { _settings.NativeNotifications = value; AppSettingsStore.Save(_settings); OnPropertyChanged(); }
    }

    /// <summary>Own bottom-right toast cards (the native style).</summary>
    public bool NotificationIsNative
    {
        get => !string.Equals(_settings.NotificationStyle, "System", StringComparison.OrdinalIgnoreCase);
        set
        {
            // Idempotent: TwoWay radio bindings write the same value back on
            // DataContext attach, and a non-guarded setter ping-pongs with the
            // paired NotificationIsSystem radio forever (UI-thread hang).
            if (value == NotificationIsNative) return;
            _settings.NotificationStyle = value ? "Native" : "System";
            AppSettingsStore.Save(_settings);
            NotificationService.Style = _settings.NotificationStyle;
            OnPropertyChanged();
            OnPropertyChanged(nameof(NotificationIsSystem));
        }
    }

    /// <summary>Windows system notifications.</summary>
    public bool NotificationIsSystem
    {
        get => string.Equals(_settings.NotificationStyle, "System", StringComparison.OrdinalIgnoreCase);
        set
        {
            if (value == NotificationIsSystem) return;
            _settings.NotificationStyle = value ? "System" : "Native";
            AppSettingsStore.Save(_settings);
            NotificationService.Style = _settings.NotificationStyle;
            OnPropertyChanged();
            OnPropertyChanged(nameof(NotificationIsNative));
        }
    }

    public int[] NotificationLimitOptions { get; } = { 1, 2, 3, 4, 5 };

    public int SelectedNotificationLimit
    {
        get => Math.Clamp(_settings.MaxVisibleNotifications, 1, 5);
        set
        {
            _settings.MaxVisibleNotifications = Math.Clamp(value, 1, 5);
            AppSettingsStore.Save(_settings);
            NotificationService.MaxVisible = _settings.MaxVisibleNotifications;
            OnPropertyChanged();
        }
    }

    /// <summary>When on, toast bodies show "Text" instead of the message content.</summary>
    public bool HideMessageTextInNotifications
    {
        get => _settings.HideMessageTextInNotifications;
        set { if (value == _settings.HideMessageTextInNotifications) return; _settings.HideMessageTextInNotifications = value; AppSettingsStore.Save(_settings); OnPropertyChanged(); }
    }

    public string ScreenCaptureMode
    {
        get => _screenCaptureMode;
        set
        {
            if (!SetProperty(ref _screenCaptureMode, NormalizeCaptureMode(value))) return;
            _settings.ScreenCaptureMode = _screenCaptureMode;
            AppSettingsStore.Save(_settings);
            if (_calls is not null) _calls.ScreenCaptureMode = _screenCaptureMode;
        }
    }

    public string ScreenShareQuality
    {
        get => _screenShareQuality;
        set
        {
            if (!SetProperty(ref _screenShareQuality, NormalizeQuality(value))) return;
            _settings.ScreenShareQuality = _screenShareQuality;
            AppSettingsStore.Save(_settings);
            if (_calls is not null) _calls.ScreenShareQuality = _screenShareQuality;
            OnPropertyChanged(nameof(CanApplyShareSettings));
        }
    }

    /// <summary>Draw the mouse cursor into the shared frames (default on).</summary>
    public bool ScreenShareShowCursor
    {
        get => _settings.ScreenShareShowCursor;
        set
        {
            if (_settings.ScreenShareShowCursor == value) return;
            _settings.ScreenShareShowCursor = value;
            AppSettingsStore.Save(_settings);
            if (_calls is not null) _calls.ScreenShareShowCursor = value;
            OnPropertyChanged();
        }
    }

    public string ChatSearch
    {
        get => _chatSearch;
        set
        {
            if (!SetProperty(ref _chatSearch, value)) return;
            // Combined search: filter own chats live and query the user directory
            // at the same time — no mode switch, both result sets stay visible.
            _userSearchCts?.Cancel();
            _searchResults.Clear();
            OnPropertyChanged(nameof(IsGlobalResultsVisible));
            OnPropertyChanged(nameof(IsSearchActive));
            ApplyChatFilter();
            if (!string.IsNullOrWhiteSpace(value))
                _ = SearchUsersAsync(value);
        }
    }

    public ObservableCollection<UserSearchResultViewModel> SearchResults => _searchResults;


    public string DraftText
    {
        get => _draftText;
        set
        {
            if (!SetProperty(ref _draftText, value)) return;
            OnPropertyChanged(nameof(CanSend));
            if (!string.IsNullOrWhiteSpace(value)) _ = NotifyTypingAsync();
            else _ = NotifyTypingAsync(stopped: true);
        }
    }

    public bool CanSend => !_sendingMessage && SelectedChat is not null && !string.IsNullOrWhiteSpace(DraftText);

    public ChatViewModel? SelectedChat
    {
        get => _selectedChat;
        set
        {
            if (_reorderingChats)
            {
                // ListBox drops selection while rows are removed/reinserted during a
                // background reorder; keep the field but suppress the reload side
                // effects — the selection is restored right after the reorder.
                _selectedChat = value;
                return;
            }
            if (SetProperty(ref _selectedChat, value))
            {
                CloseMessageMenu();
                IsEmojiOpen = false;
                HasChat = value is not null;
                ShowEmptyState = value is null;
                UpdateThreadInfo();
                OnPropertyChanged(nameof(CanSend));
                if (value is not null)
                {
                    _ = LoadMessagesAsync(value.Model.Id);
                    _ = LoadChatAvatarAsync(value);
                }
                else
                {
                    ClearConversation();
                }
            }
        }
    }

    // ---------- Startup and service wiring ----------

    public void Attach(RealtimeClient realtime, CallService calls)
    {
        _realtime = realtime;
        _calls = calls;
        _calls.ScreenShareFps = Math.Clamp(_settings.ScreenShareFps, 10, 60);
        _calls.ScreenCaptureMode = NormalizeCaptureMode(_settings.ScreenCaptureMode);
        _calls.ScreenShareQuality = NormalizeQuality(_settings.ScreenShareQuality);
        _calls.ScreenShareShowCursor = _settings.ScreenShareShowCursor;

        _calls.Incoming += OnCallIncoming;
        _calls.StateChanged += OnCallStateChanged;
        _calls.SpeakingChanged += OnCallSpeakingChanged;
        _calls.StatsUpdated += OnCallStatsUpdated;
        _calls.ScreenShareStateChanged += OnCallScreenShareStateChanged;
        _calls.ScreenShareRequested += OpenScreenPicker;
        _calls.PeerMediaStateChanged += OnCallPeerMediaStateChanged;
        _calls.RawScreenFrameReceived += OnRawScreenFrame;
        _calls.LocalScreenFrameReceived += OnLocalScreenFrame;
        _calls.Busy += OnCallBusy;

        StartUiHangWatchdog();
    }

    /// <summary>Pings the UI dispatcher from a background thread and logs any
    /// response slower than 150ms — turns "прилодуха зависает" reports into
    /// measurable block times in call.&lt;pid&gt;.log.</summary>
    private void StartUiHangWatchdog()
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(300);
                long start = Stopwatch.GetTimestamp();
                var done = new ManualResetEventSlim(false);
                Dispatcher.UIThread.Post(() => done.Set());
                bool finished = done.Wait(2000);
                long ms = (Stopwatch.GetTimestamp() - start) * 1000 / Stopwatch.Frequency;
                if (!finished || ms > 150)
                    CallLogger.Info($"UI WATCHDOG: dispatcher responded in {ms}ms (blocked UI thread)");
            }
        })
        { IsBackground = true, Name = "ui-watchdog" };
        t.Start();
    }

    private Bitmap? _callScreenFrame;
    private DateTimeOffset _lastScreenFrameUtc;
    private bool _isShareSettingsVisible;
    private Bitmap? _ownScreenFrame;

    // Ping-pong pairs: the Image control only repaints when the bound Bitmap
    // REFERENCE changes, so writing new pixels into a single WriteableBitmap
    // showed a frozen picture that refreshed once per second (with the call
    // timer) no matter how many frames were decoded.
    private readonly WriteableBitmap?[] _callScreenBitmaps = new WriteableBitmap[2];
    private int _callScreenBitmapIndex;
    private readonly WriteableBitmap?[] _ownScreenBitmaps = new WriteableBitmap[2];
    private int _ownScreenBitmapIndex;

    /// <summary>Native call video: the latest shared-screen frame from the peer
    /// (viewer side of the native WebRTC share).</summary>
    public Bitmap? CallScreenFrame
    {
        get => _callScreenFrame;
        private set
        {
            if (value is null)
            {
                for (int i = 0; i < _callScreenBitmaps.Length; i++)
                {
                    _callScreenBitmaps[i]?.Dispose();
                    _callScreenBitmaps[i] = null;
                }
            }
            SetProperty(ref _callScreenFrame, value);
            OnPropertyChanged(nameof(HasCallScreenFrame));
            OnPropertyChanged(nameof(IsViewingRemoteScreen));
        }
    }
    public bool HasCallScreenFrame => _callScreenFrame is not null;

    /// <summary>Local preview of our own shared screen (small chip near the mic).</summary>
    public Bitmap? OwnScreenFrame
    {
        get => _ownScreenFrame;
        private set
        {
            if (value is null)
            {
                for (int i = 0; i < _ownScreenBitmaps.Length; i++)
                {
                    _ownScreenBitmaps[i]?.Dispose();
                    _ownScreenBitmaps[i] = null;
                }
            }
            SetProperty(ref _ownScreenFrame, value);
            OnPropertyChanged(nameof(HasOwnScreenFrame));
            OnPropertyChanged(nameof(IsSelfSharePreviewVisible));
        }
    }
    public bool HasOwnScreenFrame => _ownScreenFrame is not null;

    /// <summary>True while we are the viewer of the peer's shared screen: the
    /// stream replaces the avatar in the call overlay and the header moves up.</summary>
    public bool IsViewingRemoteScreen => _callScreenFrame is not null && !_isScreenSharing;

    /// <summary>True while we share our screen: own preview chip is shown near the mic.</summary>
    public bool IsSelfSharePreviewVisible => _isScreenSharing && _ownScreenFrame is not null;

    private DateTimeOffset _lastRemoteBlitUtc;

    private void OnRawScreenFrame(byte[] pixels, int width, int height, int stride)
    {
        _lastScreenFrameUtc = DateTimeOffset.UtcNow;
        // Throttle UI blits to ~40fps: the UI-thread memcpy of a 1080p frame is
        // expensive and above this the eye cannot tell the difference anyway.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if ((now - _lastRemoteBlitUtc).TotalMilliseconds < 24) return;
        _lastRemoteBlitUtc = now;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                WriteableBitmap bmp = BlitRawFrame(pixels, width, height, stride, _callScreenBitmaps, ref _callScreenBitmapIndex);
                // Assigning the (alternating) reference EVERY frame is what makes
                // Avalonia actually repaint — pixel writes into one bitmap do not.
                CallScreenFrame = bmp;
            }
            catch { }
        });
    }

    private void OnLocalScreenFrame(byte[] pixels, int width, int height, int stride)
    {
        // Already throttled to ~30fps by the capture loop.
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                WriteableBitmap bmp = BlitRawFrame(pixels, width, height, stride, _ownScreenBitmaps, ref _ownScreenBitmapIndex);
                OwnScreenFrame = bmp;
            }
            catch { }
        });
    }

    /// <summary>
    /// Renders a raw BGRA frame from the native WebRTC share by blitting into a
    /// ping-pong pair of WriteableBitmaps and returning the one just written.
    /// The caller must publish the returned reference so the Image control
    /// invalidates — Avalonia only repaints when the bound Bitmap changes.
    /// No JPEG decode, no per-frame allocation, 60fps-capable.
    /// </summary>
    private static unsafe WriteableBitmap BlitRawFrame(byte[] pixels, int width, int height, int stride,
        WriteableBitmap?[] pair, ref int index)
    {
        // Downscale to at most 1920px before it hits the UI. The cap must not be
        // below the share resolutions (720p/1080p/1440p), or changing them would
        // not change anything the viewer can see. Only 1440p+ takes the
        // per-pixel scale path; 720p/1080p are a straight memcpy.
        int dstW = Math.Min(width, 1920);
        int dstH = Math.Max(2, (int)((long)height * dstW / width));
        int dstStride = dstW * 4;

        WriteableBitmap? bitmap = pair[index];
        if (bitmap is not null
            && (bitmap.PixelSize.Width != dstW || bitmap.PixelSize.Height != dstH))
        {
            bitmap.Dispose();
            bitmap = null;
            pair[index] = null;
        }
        if (bitmap is null)
        {
            bitmap = new WriteableBitmap(
                new global::Avalonia.PixelSize(dstW, dstH),
                new global::Avalonia.Vector(96, 96),
                global::Avalonia.Platform.PixelFormat.Bgra8888,
                global::Avalonia.Platform.AlphaFormat.Premul);
            pair[index] = bitmap;
        }
        using var fb = bitmap.Lock();
        long blitStart = Stopwatch.GetTimestamp();
        fixed (byte* src = pixels)
        {
            byte* dst = (byte*)fb.Address;
            if (dstW == width)
            {
                int copyBytes = Math.Min(dstStride, fb.RowBytes);
                for (int row = 0; row < Math.Min(dstH, height); row++)
                    Buffer.MemoryCopy(src + (nint)row * stride, dst + (nint)row * fb.RowBytes, copyBytes, copyBytes);
            }
            else
            {
                int xStep = (int)(((long)width << 16) / dstW);
                int yStep = (int)(((long)height << 16) / dstH);
                for (int dy = 0; dy < dstH; dy++)
                {
                    byte* srow = src + (nint)((dy * yStep) >> 16) * stride;
                    byte* drow = dst + (nint)dy * fb.RowBytes;
                    for (int dx = 0; dx < dstW; dx++)
                    {
                        int so = ((dx * xStep) >> 16) * 4;
                        int dof = dx * 4;
                        drow[dof] = srow[so];
                        drow[dof + 1] = srow[so + 1];
                        drow[dof + 2] = srow[so + 2];
                        drow[dof + 3] = 255;
                    }
                }
            }
        }
        long blitMs = (Stopwatch.GetTimestamp() - blitStart) * 1000 / Stopwatch.Frequency;
        if (blitMs > 40)
            CallLogger.Info($"UI WATCHDOG: slow blit {blitMs}ms {width}x{height}");

        // Swap: next frame writes into the other bitmap while the UI shows this one.
        index ^= 1;
        return bitmap;
    }

    public async Task InitializeAsync()
    {
        // Estimating cache size walks the WebView2 directories recursively (tens of
        // thousands of files); doing it here froze the window right after login.
        _ = Task.Run(UpdateCacheSizeText);
        ApplyActiveServer();

        // The call WebView must not delay startup: on a cold start it navigates and
        // waits for the page for many seconds, which froze everything after login.
        // Chats and realtime load first; the engine warms up in the background.
        _ = Task.Run(async () =>
        {
            try
            {
                await _calls!.InitializeAsync();
            }
            catch (Exception ex)
            {
                global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    CallEngineReady = false;
                    StatusText = "Call engine unavailable: " + ex.Message;
                });
            }
        });

        try
        {
            AppLog.Info("Init: loading client config…");
            ClientConfig config = await _api.GetClientConfigAsync();
            _allowDeleteOthers = config.AllowDeleteOthersMessages;
        }
        catch
        {
            _allowDeleteOthers = true;
        }
        AppLog.Info("Init: client config loaded.");

        _ = LoadLimitsFromServerAsync();
        try
        {
            await RefreshChatsAsync(selectFirst: false);
            AppLog.Info("Init: chats loaded.");
        }
        catch (Exception ex)
        {
            StatusText = "Could not load chats. Retrying…";
            AppLog.Error("Initial chat load failed: " + ex.Message);
        }

        CacheService.InMemoryCleanup = () =>
        {
            _images.Clear();
            _voiceCache.Clear();
            _listenedVoices.Clear();
            _unreadCounts.Clear();
            AppLog.Info("In-memory caches cleared.");
        };
        ShowCompletionNotice();
        if (IsUpdateSupported) _ = CheckForUpdatesSilentAsync();
        AppLog.Info("Avalonia main window ready.");
    }

    public void StartRealtime() => _realtime?.Start();

    public void StopRealtime()
    {
        _callDurationTimer.Stop();
        _realtime?.Dispose();
        _typingResetCts?.Cancel();
    }

    public void Dispose()
    {
        StopRealtime();
        _voiceRecordTimer.Stop();
        _voiceProgressTimer.Stop();
        try { _ = RunVoiceScriptAsync("window.voicePlayer && window.voicePlayer.stop();"); }
        catch { }
        _voiceAssetServer?.Dispose();
        _voiceAssetServer = null;
        _videoPlayer?.Dispose();
        _videoPlayer = null;
        _calls?.Dispose();
        AppLog.Added -= OnAppLogAdded;
        CacheService.InMemoryCleanup = null;
    }

    // ---------- Chats and messages ----------

    public async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            try { await _api.HeartbeatAsync(); }
            catch { /* polling must continue */ }

            await RefreshChatsAsync(selectFirst: false);
            // Polling refresh of an already-open chat: merge in the background,
            // the spinner overlay is only for opening a chat / initial load.
            await LoadMessagesAsync(showSpinner: false);
        }
        catch (Exception ex)
        {
            AppLog.Error("Refresh failed: " + ex.Message);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task RefreshChatsAsync(bool selectFirst, string? selectChatId = null)
    {
        ChatListResponse response = await _api.GetChatsAsync();
        string? previousId = SelectedChat?.Model.Id;
        _allChats = response.Items;
        _hasFavorites = response.Items.Any(c => c.IsFavorites);
        OnPropertyChanged(nameof(HasFavorites));

        ApplyChatFilter();
        OnPropertyChanged(nameof(HasAnyChats));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateText));

        ChatSummary? selected = _allChats.FirstOrDefault(c =>
            c.Id == (selectChatId ?? previousId));
        if (selected is null && selectFirst)
            selected = _allChats.FirstOrDefault();

        if (SelectedChat is null || SelectedChat.Model.Id != selected?.Id)
            SelectedChat = selected is null ? null : FindChatViewModel(selected.Id);

        if (SelectedChat is not null && previousId != SelectedChat.Model.Id)
            _readSignature = string.Empty;
    }

    private ChatViewModel? FindChatViewModel(string id)
        => Chats.FirstOrDefault(c => c.Model.Id == id)
           ?? Chats.FirstOrDefault(c => c.Model.Id == id);

    private void StartChatWithFirstResult()
    {
        if (_searchResults.Count == 0) return;
        _ = StartChatWithUserAsync(_searchResults[0].Model.Username);
    }

    private async Task SearchUsersAsync(string query)
    {
        _userSearchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _userSearchCts = cts;
        string trimmed = query.Trim().TrimStart('@').Trim();

        if (trimmed.Length == 0)
        {
            _searchResults.Clear();
            OnPropertyChanged(nameof(IsGlobalResultsVisible));
            return;
        }

        try
        {
            await Task.Delay(250, cts.Token);
            IReadOnlyList<UserProfile> users = await _api.SearchUsersAsync(trimmed, cts.Token);
            if (cts.IsCancellationRequested) return;
            _searchResults.Clear();
            foreach (UserProfile user in users
                .Where(u => !string.Equals(u.Id, _user.Id, StringComparison.OrdinalIgnoreCase))
                .Take(8))
            {
                _searchResults.Add(new UserSearchResultViewModel(this, user));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Warn("User search failed: " + ex.Message);
        }
        finally
        {
            OnPropertyChanged(nameof(IsGlobalResultsVisible));
        }
    }

    private async Task StartChatWithUserAsync(string? username)
    {
        if (string.IsNullOrWhiteSpace(username)) return;
        try
        {
            ChatSummary chat = await _api.CreateChatAsync(username);
            _userSearchCts?.Cancel();
            ChatSearch = string.Empty;
            _searchResults.Clear();
            OnPropertyChanged(nameof(IsGlobalResultsVisible));
            await RefreshChatsAsync(selectFirst: false, selectChatId: chat.Id);
            ChatViewModel? opened = Chats.FirstOrDefault(c => c.Model.Id == chat.Id);
            if (opened is not null && !ReferenceEquals(SelectedChat, opened))
                SelectedChat = opened;
            StatusText = "Chat with @" + username + " is ready.";
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
    }

    private void ApplyChatFilter()
    {
        string query = ChatSearch.Trim();
        IEnumerable<ChatSummary> source = _allChats;
        if (query.Length > 0)
        {
            source = source.Where(c =>
                c.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (c.Username?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || (c.LastMessageText?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        List<ChatSummary> items = source.ToList();
        string? selectedId = SelectedChat?.Model.Id;
        ChatViewModel? selectedBefore = SelectedChat;

        // Reuse view models instead of rebuilding the collection. Clearing Chats on every
        // refresh made the ListBox drop its selection, so chats looked like they never opened.
        var existing = new Dictionary<string, ChatViewModel>(StringComparer.Ordinal);
        foreach (ChatViewModel chat in Chats)
            existing[chat.Model.Id] = chat;

        var desired = new List<ChatViewModel>(items.Count);
        foreach (ChatSummary chat in items)
        {
            if (!existing.TryGetValue(chat.Id, out ChatViewModel? vm))
            {
                vm = new ChatViewModel(this, chat);
                string? avatar = DisplayAvatar(chat.AvatarDisplayUrl, chat.AvatarUrl);
                if (!string.IsNullOrWhiteSpace(avatar))
                    _ = LoadChatAvatarAsync(vm);
            }
            else
            {
                string? previousAvatar = DisplayAvatar(vm.Model.AvatarDisplayUrl, vm.Model.AvatarUrl);
                vm.Update(chat);
                string? avatar = DisplayAvatar(chat.AvatarDisplayUrl, chat.AvatarUrl);
                if (!string.Equals(previousAvatar, avatar, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(avatar))
                {
                    _ = LoadChatAvatarAsync(vm);
                }
            }

            int unread = chat.UnreadCount;
            if (_unreadCounts.TryGetValue(chat.Id, out int pending) && pending > unread)
                unread = pending;
            vm.SetUnread(unread);
            desired.Add(vm);
        }

        for (int i = 0; i < desired.Count; i++)
        {
            if (i < Chats.Count && ReferenceEquals(Chats[i], desired[i]))
                continue;
            if (Chats.Contains(desired[i]))
                Chats.Remove(desired[i]);
            Chats.Insert(Math.Min(i, Chats.Count), desired[i]);
        }

        // Rows jump under the cursor while a refresh reorders the live list,
        // which makes clicks land on the wrong chat. Defer Remove/Insert until
        // the cursor leaves the chat list; data updates already applied above.
        if (_chatListPointerOver)
        {
            _chatListOrderDirty = true;
        }
        else
        {
            _reorderingChats = true;
            try
            {
                for (int i = Chats.Count - 1; i >= 0; i--)
                {
                    if (!desired.Contains(Chats[i]))
                        Chats.RemoveAt(i);
                }

                for (int i = 0; i < desired.Count; i++)
                {
                    if (i < Chats.Count && ReferenceEquals(Chats[i], desired[i]))
                        continue;
                    if (Chats.Contains(desired[i]))
                        Chats.Remove(desired[i]);
                    Chats.Insert(Math.Min(i, Chats.Count), desired[i]);
                }
            }
            finally
            {
                _reorderingChats = false;
            }
        }

        if (selectedId is not null)
        {
            ChatViewModel? restored = Chats.FirstOrDefault(c => c.Model.Id == selectedId);
            if (restored is not null)
            {
                if (ReferenceEquals(SelectedChat, restored))
                {
                    // already selected
                }
                else if (ReferenceEquals(selectedBefore, restored))
                {
                    // The ListBox dropped this selection during the reorder above;
                    // put it back silently instead of reloading the whole chat.
                    _selectedChat = restored;
                    OnPropertyChanged(nameof(SelectedChat));
                }
                else
                {
                    SelectedChat = restored;
                }
            }
            else
            {
                SelectedChat = null;
            }
        }
    }

    private bool _chatListPointerOver;
    private bool _chatListOrderDirty;
    private bool _reorderingChats;

    /// <summary>Called by the view when the cursor enters or leaves the chat list.</summary>
    public void ChatListPointerOverChanged(bool over)
    {
        _chatListPointerOver = over;
        if (!over && _chatListOrderDirty)
        {
            _chatListOrderDirty = false;
            ApplyChatFilter();
        }
    }

    private async Task LoadChatAvatarAsync(ChatViewModel target)
    {
        string? url = DisplayAvatar(target.Model.AvatarDisplayUrl, target.Model.AvatarUrl);
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Bitmap? bitmap = await _images.LoadAsync(ResolveMediaUrl(url), 80);
            if (bitmap is not null)
                target.SetAvatar(bitmap);
        }
        catch
        {
            // Initial letter remains visible.
        }
    }

    private async Task LoadUserAvatarAsync(UserSearchResultViewModel target, UserProfile user)
    {
        string? url = DisplayAvatar(user.AvatarDisplayUrl, user.AvatarUrl);
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Bitmap? bitmap = await _images.LoadAsync(ResolveMediaUrl(url), 32);
            if (bitmap is not null)
                target.SetAvatar(bitmap);
        }
        catch
        {
            // Initial letter remains visible.
        }
    }

    private async Task LoadCallAvatarAsync(string? chatId, string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            CallPeerAvatar = null;
            return;
        }
        try
        {
            Bitmap? bitmap = await _images.LoadAsync(ResolveMediaUrl(url), 112);
            if (bitmap is null) return;
            if (chatId is null || SelectedChat?.Model.Id == chatId)
                CallPeerAvatar = bitmap;
        }
        catch
        {
            // Keep the text initial if the generated PNG cannot be loaded.
        }
    }

    private async Task LoadSenderAvatarAsync(MessageViewModel target, string url)
    {
        try
        {
            Bitmap? bitmap = await _images.LoadAsync(url, 48);
            if (bitmap is not null) target.SetSenderAvatar(bitmap);
        }
        catch
        {
            // Initial letter remains visible.
        }
    }

    /// <summary>Кеш последних сообщений по чатам (Telegram-style): клик по чату
    /// мгновенно показывает историю из кеша, свежие данные догружаются в фоне.
    /// Хранятся лёгкие DTO, не view-модели — память почти не растёт.</summary>
    private static readonly Dictionary<string, IReadOnlyList<ChatMessage>> MessageCache = new();
    private const int MaxCachedChats = 30;
    private CancellationTokenSource? _loadCts;

    private async Task LoadMessagesAsync(string? chatId = null, bool showSpinner = true)
    {
        chatId ??= SelectedChat?.Model.Id;
        if (chatId is null) return;

        // Пользовательский клик по чату отменяет предыдущую загрузку: быстрые
        // клики не должны складывать тяжёлые синхронные рендеры в очередь на
        // UI-потоке (это и было «приложуха лагает»). Фоновые обновления
        // (showSpinner: false) ничего не отменяют.
        if (showSpinner)
        {
            _loadCts?.Cancel();
            _loadCts = new CancellationTokenSource();
        }
        CancellationToken token = _loadCts?.Token ?? CancellationToken.None;

        // Кеш: сразу рисуем последнюю известную историю без спиннера.
        bool hasCache = MessageCache.TryGetValue(chatId, out IReadOnlyList<ChatMessage>? cached)
                        && cached is { Count: > 0 };
        if (hasCache && SelectedChat?.Model.Id == chatId)
        {
            _messages = cached!;
            ApplyMessageDelta(cached!);
            showSpinner = false;
        }

        IsMessagesLoading = showSpinner;
        try
        {
            if (showSpinner) await Task.Delay(30);
            MessageListResponse response = await _api.GetMessagesAsync(chatId);
            if (token.IsCancellationRequested || SelectedChat?.Model.Id != chatId) return;

            PrunePendingDuplicates(response.Items);
            _messages = response.Items;
            CacheMessages(chatId, response.Items);
            ApplyMessageDelta(response.Items);

            // Пины и отметка о прочтении не должны держать спиннер: они
            // догружаются в фоне, рендер уже отработал.
            _ = RefreshPinnedAsync(chatId);
            _ = MarkReadAsync(chatId, response.Items, token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (!token.IsCancellationRequested) IsMessagesLoading = false;
        }
    }

    private void CacheMessages(string chatId, IReadOnlyList<ChatMessage> items)
    {
        MessageCache[chatId] = items;
        while (MessageCache.Count > MaxCachedChats)
            MessageCache.Remove(MessageCache.Keys.First());
    }

    /// <summary>Отметка «прочитано» с дебаунсом: при быстрых кликах по чатам
    /// лишние запросы не уходят, а спиннер загрузки на это не тратится.</summary>
    private async Task MarkReadAsync(string chatId, IReadOnlyList<ChatMessage> items, CancellationToken token)
    {
        try
        {
            string signature = BuildMessageSignature(items);
            string readSignature = chatId + ":" + signature;
            if (_readSignature == readSignature) return;
            await Task.Delay(250, token);
            if (token.IsCancellationRequested || SelectedChat?.Model.Id != chatId) return;
            await _api.MarkReadAsync(chatId);
            _readSignature = readSignature;
            if (SelectedChat is not null)
            {
                SelectedChat.ClearUnread();
                _unreadCounts.Remove(chatId);
            }
        }
        catch (OperationCanceledException) { }
        catch { /* отметка прочтения не критична */ }
    }

    /// <summary>True while a chat's history is being fetched and rendered; the chat
    /// area shows a spinner instead of an empty (or half-built) list.</summary>
    public bool IsMessagesLoading { get => _isMessagesLoading; private set => SetProperty(ref _isMessagesLoading, value); }
    private bool _isMessagesLoading;

    /// <summary>True when the user scrolled up away from the newest messages;
    /// drives the floating "jump to bottom" button.</summary>
    public bool IsScrolledUpFromEnd { get => _isScrolledUpFromEnd; set => SetProperty(ref _isScrolledUpFromEnd, value); }
    private bool _isScrolledUpFromEnd;

    private async Task RefreshPinnedAsync(string chatId)
    {
        IReadOnlyList<ChatMessage> pinned;
        try
        {
            pinned = (await _api.GetPinnedMessagesAsync(chatId)).Items;
        }
        catch
        {
            pinned = _messages.Where(m => !string.IsNullOrWhiteSpace(m.PinScope)).ToList();
        }
        if (SelectedChat?.Model.Id != chatId) return;

        PinnedMessages.Clear();
        foreach (ChatMessage message in pinned.OrderByDescending(m => m.CreatedAt))
            PinnedMessages.Add(new MessageViewModel(this, message));
        HasPinned = PinnedMessages.Count > 0;
    }

    private void RenderMessages()
    {
        List<ChatMessage> ordered = _messages.Concat(_pendingMessages)
            .OrderBy(m => m.CreatedAt).ToList();
        string signature = (SelectedChat?.Model.Id ?? string.Empty) + "|" + BuildMessageSignature(ordered);
        if (signature == _renderedMessageSignature && Messages.Count == ordered.Count) return;
        _renderedMessageSignature = signature;

        double previousOffset = _window.GetMessagesOffset();
        // A queued scroll-to-end (e.g. right after sending) must not be cancelled by
        // subsequent renders caused by realtime messages arriving before layout settles.
        bool wasNearEnd = Messages.Count == 0
            || _window.IsStickingToBottom
            || _window.IsMessagesAtEnd()
            || _window.HasPendingScrollToEnd;
        DateTime[] days = ordered.Select(m => m.CreatedAt.ToLocalTime().Date).ToArray();
        bool[] separators = new bool[ordered.Count];
        for (int i = 0; i < ordered.Count; i++)
            separators[i] = i == 0 || days[i] != days[i - 1];

        // Reuse view models whose underlying message is unchanged. A full rebuild
        // (realtime merge, edit, pending-upload completion) then keeps thumbnails,
        // players and download state instead of flickering the history back to
        // placeholders and re-decoding every media card.
        var previousVms = new Dictionary<string, MessageViewModel>(Messages.Count);
        foreach (MessageViewModel old in Messages) previousVms[old.Id] = old;

        Messages.Clear();
        for (int i = 0; i < ordered.Count; i++)
        {
            ChatMessage message = ordered[i];
            bool previousInGroup = i > 0 && !separators[i] && IsSameGroup(ordered[i - 1], message);
            bool nextInGroup = i + 1 < ordered.Count
                               && !separators[i + 1]
                               && IsSameGroup(message, ordered[i + 1]);
            MessageViewModel vm;
            if (previousVms.TryGetValue(message.Id, out MessageViewModel? reused) && reused.Model == message)
            {
                vm = reused;
                vm.ShowDaySeparator = separators[i];
                vm.DaySeparator = FormatDaySeparator(days[i]);
                vm.IsGroupStart = previousInGroup;
                vm.IsGroupEnd = !nextInGroup;
            }
            else
            {
                vm = AttachMessageViewModel(message, separators[i], days[i],
                    previousInGroup, nextInGroup, allowInlineVideoPrefetch: i >= ordered.Count - 12);
            }
            Messages.Add(vm);
        }
        // Applied after layout, otherwise ScrollToEnd clamps against the old Extent.
        if (wasNearEnd) _window.ScrollToMessagesEnd();
        else _window.RestoreMessagesOffset(previousOffset);
    }

    /// <summary>Builds the view model for one message and kicks off its async
    /// loads (avatar, thumbnails, poll state, link preview). Shared by the full
    /// render and by incremental appends.</summary>
    private MessageViewModel AttachMessageViewModel(
        ChatMessage message, bool showSeparator, DateTime day,
        bool previousInGroup, bool nextInGroup, bool allowInlineVideoPrefetch)
    {
        var vm = new MessageViewModel(this, message)
        {
            ShowDaySeparator = showSeparator,
            DaySeparator = FormatDaySeparator(day),
            IsGroupStart = previousInGroup,
            IsGroupEnd = !nextInGroup
        };
        if (message.IsVoice && _listenedVoices.Contains(message.Id))
            vm.MarkListened();
        string? senderAvatar = DisplayAvatar(message.Sender.AvatarDisplayUrl, message.Sender.AvatarUrl);
        if (!string.IsNullOrWhiteSpace(senderAvatar))
            _ = LoadSenderAvatarAsync(vm, ResolveMediaUrl(senderAvatar));
        if (!message.IsVoice && message.ParseMedia() is MediaPayload media && IsMediaKind(media.Kind))
        {
            string resolvedUrl = ResolveMediaUrl(media.Url);
            // Content already on disk (downloaded earlier) renders immediately
            // even with auto-download off.
            string? cachedFile = _images.TryGetCachedFilePath(resolvedUrl, media.FileName);
            if (cachedFile is not null)
            {
                vm.SetDownloaded(cachedFile);
                if (vm.IsVideo) vm.InlineVideoUrl = cachedFile;
                // Only photos and videos decode a preview; documents stay cards.
                if (vm.IsPhoto || vm.IsVideo)
                {
                    // Photos decode straight from the local file; videos grab the
                    // poster frame through the remote URL as usual.
                    string thumbUrl = vm.IsVideo ? resolvedUrl : new Uri(cachedFile).AbsoluteUri;
                    _ = LoadMessageThumbnailAsync(vm, thumbUrl, video: vm.IsVideo);
                }
                else if (vm.IsTextFile)
                {
                    _ = LoadTextPreviewAsync(vm, cachedFile);
                }
            }
            else if (_settings.AutoDownloadMedia)
            {
                // Poster capture spins up a WebView and plays the video — expensive.
                // Only the recent tail gets posters; older videos show the dark tile
                // until opened (their inline download would hammer the machine too).
                bool recentVideo = vm.IsVideo && allowInlineVideoPrefetch;
                if (vm.IsVideo && recentVideo)
                {
                    _ = LoadMessageThumbnailAsync(vm, resolvedUrl, video: true);
                    _ = LoadInlineVideoAsync(vm, resolvedUrl, media.FileName);
                }
                else if (vm.IsVideo)
                {
                    vm.MarkThumbnailFailed(); // stop the spinner; tile loads on open
                }
                else if (vm.IsPhoto)
                {
                    _ = LoadMessageThumbnailAsync(vm, resolvedUrl, video: false);
                }
                else if (vm.IsTextFile)
                {
                    // Text files are usually small; fetching them yields a preview.
                    _ = DownloadTextPreviewAsync(vm, resolvedUrl, media.FileName);
                }
            }
        }
        else if (message.IsVoice && message.ParseVoice() is VoicePayload voice && !_settings.AutoDownloadMedia)
        {
            string voiceUrl = ResolveMediaUrl(voice.Url);
            string? cachedVoice = _images.TryGetCachedFilePath(voiceUrl, FileNameForVoiceUrl(voiceUrl));
            if (cachedVoice is not null) vm.SetDownloaded(cachedVoice);
        }
        else if (vm.HasPoll)
        {
            _ = LoadPollStateAsync(vm);
        }
        RequestLinkPreview(vm);
        return vm;
    }

    /// <summary>Fetches the live poll state (counts, voters, closed, my vote) and
    /// applies it to the poll card in place — no chat reload.</summary>
    private async Task LoadPollStateAsync(MessageViewModel target)
    {
        ParsedPoll? poll = target.Model.ParsePoll();
        if (poll is null || SelectedChat is null) return;
        try
        {
            PollDto state = await _api.GetPollAsync(SelectedChat.Model.Id, poll.PollId);
            await Dispatcher.UIThread.InvokeAsync(() => target.ApplyPollState(state));
        }
        catch
        {
            // The card keeps the payload's static options; voting still works.
        }
    }

    private DateTime _lastAutoScrollUtc = DateTime.MinValue;

    /// <summary>Scrolls to the end when the user is near it. Debounced: a batch of
    /// finishing thumbnails must not trigger dozens of relayouts in a row.</summary>
    private void ScrollToEndIfNearThrottled()
    {
        DateTime now = DateTime.UtcNow;
        if ((now - _lastAutoScrollUtc).TotalMilliseconds < 250) return;
        _lastAutoScrollUtc = now;
        _window.ScrollToMessagesEndIfNear();
    }

    /// <summary>Applies a freshly fetched history without rebuilding the whole UI
    /// when the change is append-only — a sent or received message, the common
    /// case. Replaced upload placeholders are dropped; anything else (edits in
    /// the middle, deletions) falls back to a full re-render.</summary>
    private void ApplyMessageDelta(IReadOnlyList<ChatMessage> fresh)
    {
        string chatId = SelectedChat?.Model.Id ?? string.Empty;
        List<ChatMessage> ordered = fresh.Concat(_pendingMessages)
            .OrderBy(m => m.CreatedAt).ToList();
        string signature = chatId + "|" + BuildMessageSignature(ordered);

        var expectedIds = ordered.Select(m => m.Id).ToList();
        var expectedSet = new HashSet<string>(expectedIds);

        // 1. Drop pending upload placeholders that now have a server counterpart.
        bool removedPending = false;
        for (int i = Messages.Count - 1; i >= 0; i--)
        {
            if (!Messages[i].Id.StartsWith("local:", StringComparison.Ordinal)) continue;
            if (!expectedSet.Contains(Messages[i].Id))
            {
                Messages.RemoveAt(i);
                removedPending = true;
            }
        }

        // 2. The remaining VMs must be an exact prefix of the expected list.
        var currentIds = Messages.Select(m => m.Id).ToList();
        bool prefix = currentIds.Count <= expectedIds.Count;
        for (int i = 0; prefix && i < currentIds.Count; i++)
            prefix = currentIds[i] == expectedIds[i];
        if (!prefix)
        {
            _renderedMessageSignature = string.Empty; // force the full rebuild
            RenderMessages();
            return;
        }

        // 3. Append just the new tail.
        for (int k = currentIds.Count; k < expectedIds.Count; k++)
        {
            ChatMessage message = ordered[k];
            ChatMessage? previous = k > 0 ? ordered[k - 1] : null;
            DateTime day = message.CreatedAt.ToLocalTime().Date;
            bool newDay = previous is null || previous.CreatedAt.ToLocalTime().Date != day;
            bool inGroup = previous is not null && !newDay && IsSameGroup(previous, message);
            if (inGroup && Messages.Count > 0)
                Messages[^1].IsGroupEnd = false;
            Messages.Add(AttachMessageViewModel(message, newDay, day,
                previousInGroup: inGroup, nextInGroup: false, allowInlineVideoPrefetch: true));
        }

        _renderedMessageSignature = signature;
        if (removedPending || expectedIds.Count > currentIds.Count)
            _window.ScrollToMessagesEndIfNear();
    }

    private async Task<Bitmap?> LoadBitmapFromUrlAsync(string url, int maxDimension)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) && parsed.IsFile)
            return await _images.LoadFromFileAsync(parsed.LocalPath, maxDimension);
        return await _images.LoadAsync(url, maxDimension);
    }

    /// <summary>Downloads the video into the local cache for the inline native preview.
    /// LibVLC reads the local file directly; null until the download is ready.</summary>
    private async Task LoadInlineVideoAsync(MessageViewModel target, string url, string fileName)
    {
        try
        {
            await _videoPrefetchGate.WaitAsync().ConfigureAwait(true);
            try
            {
                string local = _images.TryGetCachedFilePath(url, fileName)
                    ?? await _images.DownloadToFileAsync(url, fileName).ConfigureAwait(true);
                await Dispatcher.UIThread.InvokeAsync(() => target.InlineVideoUrl = local);
            }
            finally
            {
                _videoPrefetchGate.Release();
            }
        }
        catch
        {
            // The inline player stays on its poster fallback.
        }
    }

    /// <summary>Reads the first kilobytes of a downloaded text file and shows them
    /// on the file card. Runs after the file lands in the cache.</summary>
    private async Task LoadTextPreviewAsync(MessageViewModel target, string localPath)
    {
        try
        {
            const int maxBytes = 2048;
            var buffer = new byte[maxBytes];
            int read;
            await using (FileStream stream = new(localPath, FileMode.Open, FileAccess.Read,
                FileShare.Read, maxBytes, FileOptions.SequentialScan))
            {
                read = await stream.ReadAsync(buffer.AsMemory(0, maxBytes));
            }
            if (read <= 0) return;
            string text = Encoding.UTF8.GetString(buffer, 0, read);
            if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..]; // strip BOM
            if (read == maxBytes) text += Environment.NewLine + "…";
            text = text.Replace("\r\n", "\n").TrimEnd();
            string preview = text;
            await Dispatcher.UIThread.InvokeAsync(() => target.SetTextPreview(preview));
        }
        catch
        {
            // The card simply shows no preview for binary/unreadable files.
        }
    }

    /// <summary>Fetches a text file into the shared media cache so the card can
    /// show a content preview (auto-download mode only).</summary>
    private async Task DownloadTextPreviewAsync(MessageViewModel target, string url, string fileName)
    {
        try
        {
            string local = _images.TryGetCachedFilePath(url, fileName)
                ?? await _images.DownloadToFileAsync(url, fileName);
            await Dispatcher.UIThread.InvokeAsync(() => target.SetDownloaded(local));
            await LoadTextPreviewAsync(target, local);
        }
        catch
        {
            // Keep the plain download card on failure.
        }
    }

    private async Task LoadMessageThumbnailAsync(MessageViewModel target, string url, bool video = false)
    {
        try
        {
            await _thumbnailGate.WaitAsync();
            try
            {
                // A small pause between starts keeps the decode pipeline from
                // bursting right after a chat opens.
                await Task.Delay(25);
                Bitmap? bitmap = video
                    ? await _window.GetVideoPosterAsync(url)
                    : await LoadBitmapFromUrlAsync(url, 640);
                if (bitmap is not null)
                {
                    target.SetThumbnail(bitmap);
                    ScrollToEndIfNearThrottled();
                }
                else
                {
                    // No poster/thumb — stop the spinner, show a placeholder.
                    target.MarkThumbnailFailed();
                }
            }
            finally
            {
                _thumbnailGate.Release();
            }
        }
        catch
        {
            target.MarkThumbnailFailed();
        }
    }

    /// <summary>Downloads a message's media (photo, video, file or voice note) into
    /// the local cache with live progress on the card. Returns true when the file
    /// is ready to use; no-op when it is already downloaded or running.</summary>
    internal async Task<bool> DownloadMediaAsync(MessageViewModel target)
    {
        MediaPayload? media = target.Model.ParseMedia();
        VoicePayload? voice = target.Model.ParseVoice();
        string? remoteUrl = media?.Url ?? voice?.Url;
        if (string.IsNullOrWhiteSpace(remoteUrl)) return false;
        if (target.IsDownloading) return false;
        if (target.LocalMediaPath is not null)
        {
            OpenLocalMediaFile(target);
            return true;
        }

        string url = ResolveMediaUrl(remoteUrl);
        string fileName = media?.FileName ?? FileNameForVoiceUrl(url);
        target.BeginDownload();
        var progress = new Progress<double>(p => target.SetDownloadProgress(p / 100.0));
        try
        {
            string local = await _images.DownloadToFileAsync(url, fileName, progress);
            if (string.IsNullOrWhiteSpace(local) || !File.Exists(local))
                throw new InvalidOperationException("the file was not saved.");
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                target.SetDownloaded(local);
                if (target.IsVideo) target.InlineVideoUrl = local;
            });
            if (target.IsTextFile)
                await LoadTextPreviewAsync(target, local);
            if (target.IsPhoto)
            {
                Bitmap? bitmap = await _images.LoadFromFileAsync(local, 640);
                if (bitmap is not null) target.SetThumbnail(bitmap);
                else target.MarkThumbnailFailed();
            }
            else if (target.IsVideo)
            {
                Bitmap? poster = await _window.GetVideoPosterAsync(url);
                if (poster is not null) target.SetThumbnail(poster);
                else target.MarkThumbnailFailed();
            }
            StatusText = "Downloaded " + fileName;
            return true;
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(target.MarkDownloadFailed);
            StatusText = "Download failed: " + ex.Message;
            AppLog.Error("Media download failed: " + ex.Message);
            return false;
        }
    }

    private void OpenLocalMediaFile(MessageViewModel target)
    {
        if (target.LocalMediaPath is not { } path || !File.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText = "Could not open file: " + ex.Message;
        }
    }

    /// <summary>Derives a stable cache file name for a voice note URL; the same
    /// derivation is used for the disk-cache lookup after restarts.</summary>
    private static string FileNameForVoiceUrl(string url)
    {
        string name = string.Empty;
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed))
            name = Path.GetFileName(parsed.IsFile ? parsed.LocalPath : parsed.AbsolutePath);
        if (string.IsNullOrWhiteSpace(name)) name = "voice.bin";
        return name;
    }

    private void ClearConversation()
    {
        _renderedMessageSignature = string.Empty;
        Messages.Clear();
        PinnedMessages.Clear();
        HasPinned = false;
        _messages = Array.Empty<ChatMessage>();
        _pendingMessages.Clear();
        ClearComposer();
        ThreadTitle = "GoPing";
        ThreadStatus = string.Empty;
    }

    private void UpdateThreadInfo()
    {
        ChatSummary? chat = SelectedChat?.Model;
        if (chat is null)
        {
            PeerInitial = "?";
            PeerName = string.Empty;
            PeerHandle = string.Empty;
            PeerBio = string.Empty;
            PeerPresence = string.Empty;
            CanStartCall = false;
            return;
        }

        ThreadTitle = chat.Title;
        ThreadStatus = chat.IsFavorites
            ? "Saved messages"
            : chat.PeerTyping ? "typing…" : PeerStatusText(chat);

        PeerInitial = chat.IsFavorites ? string.Empty : InitialFor(chat.Title);
        PeerName = chat.Title;
        PeerHandle = string.IsNullOrWhiteSpace(chat.Username) ? string.Empty : "@" + chat.Username;
        PeerBio = chat.IsFavorites
            ? "This is your Favorites. Save messages, links and photos here so you can find them later. Only you can see this chat."
            : string.Empty;
        PeerPresence = chat.PeerTyping ? "typing…" : PeerStatusText(chat);
        NotifyPeerPresenceChanged();
        UpdateCallButtonState();

        if (chat.UnreadCount > 0)
        {
            FindChatViewModel(chat.Id)?.ClearUnread();
            _unreadCounts.Remove(chat.Id);
        }
    }

    private void PrunePendingDuplicates(IReadOnlyList<ChatMessage> remote)
    {
        foreach (ChatMessage message in remote)
        {
            for (int i = _pendingMessages.Count - 1; i >= 0; i--)
            {
                ChatMessage pending = _pendingMessages[i];
                if (pending.Sender.Id == _user.Id
                    && pending.Text == message.Text
                    && Math.Abs((pending.CreatedAt - message.CreatedAt).TotalMinutes) < 5)
                {
                    _pendingMessages.RemoveAt(i);
                    break;
                }
            }
        }
    }

    private static string BuildMessageSignature(IReadOnlyList<ChatMessage> messages)
        => string.Join("|", messages.Select(m =>
            $"{m.Id};{m.Status};{m.PinScope};{m.ReplyTo?.Id};{m.CreatedAt.Ticks};" +
            $"{m.EditedAt?.Ticks};{m.Kind};{m.Listened};{m.Text};{m.PollJson};{m.MediaJson}"));

    private static bool IsSystemMessage(ChatMessage message)
        => message.IsCall || string.Equals(message.Kind, "system", StringComparison.OrdinalIgnoreCase);

    private static bool IsSameGroup(ChatMessage previous, ChatMessage current)
    {
        if (IsSystemMessage(previous) || IsSystemMessage(current)) return false;
        if (!string.Equals(previous.Sender.Id, current.Sender.Id, StringComparison.Ordinal)) return false;
        if (previous.CreatedAt.ToLocalTime().Date != current.CreatedAt.ToLocalTime().Date) return false;
        return Math.Abs((current.CreatedAt - previous.CreatedAt).TotalMinutes) <= 3;
    }

    private async Task OpenChatFromNotificationAsync(string chatId)
    {
        try
        {
            if (_window.WindowState == WindowState.Minimized)
                _window.WindowState = WindowState.Normal;
            _window.Show();
            _window.Activate();
            ChatViewModel? chat = FindChatViewModel(chatId);
            if (chat is null)
            {
                await RefreshChatsAsync(selectFirst: false, selectChatId: chatId);
                chat = FindChatViewModel(chatId);
            }
            if (chat is not null)
                SelectedChat = chat;
        }
        catch
        {
            // Opening a chat from a toast must never crash the client.
        }
    }

    private async Task OpenFavoritesAsync()
    {
        ChatSummary? favorites = _allChats.FirstOrDefault(c => c.IsFavorites);
        if (favorites is null) return;
        SelectedChat = FindChatViewModel(favorites.Id) ?? new ChatViewModel(this, favorites);
        await LoadMessagesAsync(favorites.Id);
    }

    // ---------- Composer ----------

    private async Task SendCurrentMessageAsync()
    {
        if (_sendingMessage || SelectedChat is null) return;
        // Avalonia's TextBox inserts "\r\n" for Shift+Enter; the server rejects
        // bare "\r" as an ISO control char, so normalize to "\n" before sending.
        string text = DraftText.Trim().Replace("\r\n", "\n").Replace("\r", "\n");
        if (text.Length == 0) return;
        if (text.Length > _settings.MaxTextLength)
        {
            StatusText = $"Message is too long. Limit is {_settings.MaxTextLength} characters.";
            return;
        }

        string chatId = SelectedChat.Model.Id;
        if (_editingMessage is not null)
        {
            ChatMessage editing = _editingMessage;
            _sendingMessage = true;
            UpdateCanSend();
            try
            {
                ChatMessage updated = await _api.EditMessageAsync(editing.ChatId, editing.Id, text);
                UpsertMessage(updated);
                DraftText = string.Empty;
                ClearComposer();
                StatusText = "Message updated.";
            }
            catch (Exception ex)
            {
                StatusText = ex.Message;
            }
            finally
            {
                _sendingMessage = false;
                UpdateCanSend();
            }
            return;
        }

        ChatMessage? reply = _replyingTo;
        var pending = new ChatMessage(
            "local:" + (++_pendingSequence),
            chatId,
            new ChatMessageSender(_user.Id, _user.Username, _user.Nickname, _user.AvatarUrl),
            text,
            string.Empty,
            DateTimeOffset.UtcNow,
            reply is null ? null : new ReplyPreview(reply.Id, Shorten(MessageDisplayText(reply), 120), SenderName(reply)),
            "sending");

        _pendingMessages.Add(pending);
        DraftText = string.Empty;
        ClearComposer();
        // Delta append: only the new bubble is added to the live list. A full
        // RenderMessages() here rebuilt every container and stalled the UI.
        ApplyMessageDelta(_messages);

        _sendingMessage = true;
        UpdateCanSend();
        StatusText = "Sending…";
        try
        {
            ChatMessage sent = await _api.SendMessageAsync(chatId, text, reply?.Id);
            _pendingMessages.Remove(pending);
            // Replace the local placeholder with the real message through the
            // delta path: the local bubble is dropped, the sent one appended —
            // no history fetch, no list rebuild.
            if (_messages.All(m => m.Id != sent.Id))
                _messages = _messages.Append(sent).ToList();
            ApplyMessageDelta(_messages);
            // Sending always means the author wants to see the newest message.
            // RenderMessages() re-evaluates "near end" from a scroll offset that may
            // not have settled yet, so force the final position explicitly.
            _window.ScrollToMessagesEnd();
            SoundService.Play(AppSound.Send);
            StatusText = "Sent.";
        }
        catch (Exception ex)
        {
            _pendingMessages.Remove(pending);
            if (string.IsNullOrWhiteSpace(DraftText)) DraftText = text;
            StatusText = ex.Message;
            ApplyMessageDelta(_messages);
        }
        finally
        {
            _sendingMessage = false;
            UpdateCanSend();
        }
    }

    private void UpdateCanSend() => OnPropertyChanged(nameof(CanSend));

    /// <summary>Typing notifications are now a release feature: sent on every
    /// composer change, with an explicit <c>stopped</c> signal on pause/clear.</summary>
    private async Task NotifyTypingAsync(bool stopped = false)
    {
        string? chatId = SelectedChat?.Model.Id;
        if (chatId is null) return;
        _typingResetCts?.Cancel();
        _typingResetCts = new CancellationTokenSource();
        CancellationToken token = _typingResetCts.Token;
        try
        {
            await _api.SendTypingAsync(chatId, stopped);
            if (stopped) return;
            await Task.Delay(2500, token);
            if (SelectedChat?.Model.Id == chatId) TypingText = string.Empty;
        }
        catch
        {
            // Typing is best-effort.
        }
    }

    private void ToggleEmoji()
    {
        // The popup uses light dismiss, so clicking the toggle while it is open
        // would close and instantly reopen it — the button only opens; closing
        // happens via the ✕ button, an outside click, Escape or a chat switch.
        IsEmojiOpen = true;
        IsPollComposerOpen = false;
    }

    private void TogglePollComposer()
    {
        IsPollComposerOpen = !IsPollComposerOpen;
        if (IsPollComposerOpen)
        {
            IsEmojiOpen = false;
            ResetPollComposer();
        }
    }

    private void ResetPollComposer()
    {
        PollQuestion = string.Empty;
        PollOptionInputs.Clear();
        PollOptionInputs.Add(new PollOptionInput());
        PollOptionInputs.Add(new PollOptionInput());
    }

    private void CancelPoll()
    {
        IsPollComposerOpen = false;
        ResetPollComposer();
    }

    private void AddPollOption()
    {
        if (PollOptionInputs.Count >= 10) return;
        PollOptionInputs.Add(new PollOptionInput());
        OnPropertyChanged(nameof(PollOptionsRemainingText));
        OnPropertyChanged(nameof(CanAddPollOption));
    }

    private void RemovePollOption(object? parameter)
    {
        if (PollOptionInputs.Count <= 2) return;
        if (parameter is PollOptionInput input) PollOptionInputs.Remove(input);
        OnPropertyChanged(nameof(PollOptionsRemainingText));
        OnPropertyChanged(nameof(CanAddPollOption));
    }

    private async Task CreatePollAsync()
    {
        string question = PollQuestion.Trim();
        List<string> options = PollOptionInputs
            .Select(o => o.Text.Trim()).Where(o => o.Length > 0).Take(10).ToList();
        if (question.Length == 0 || options.Count < 2)
        {
            StatusText = "A poll needs a question and at least two options.";
            return;
        }
        if (SelectedChat is null) return;
        string chatId = SelectedChat.Model.Id;

        // Optimistic local poll card: rendered immediately from the composer
        // data; the realtime echo replaces it with the server message (the
        // "local:" placeholder is dropped by ApplyMessageDelta).
        var pollOptions = options.Select((t, i) => new PollOption($"opt{i + 1}", t, 0)).ToList();
        string pollJson = JsonSerializer.Serialize(new
        {
            pollId = "local",
            question,
            options = pollOptions.Select(o => new { id = o.Id, text = o.Text, votes = 0 })
        });
        ChatMessage pending = new(
            "local:poll-" + (++_pendingSequence),
            chatId,
            new ChatMessageSender(_user.Id, _user.Username, _user.Nickname, _user.AvatarUrl),
            string.Empty,
            string.Empty,
            DateTimeOffset.UtcNow,
            null,
            "sending",
            Kind: "poll",
            PollJson: pollJson);
        _pendingMessages.Add(pending);
        CancelPoll();
        ApplyMessageDelta(_messages);

        try
        {
            await _api.CreatePollAsync(chatId, question, options);
            StatusText = "Poll created.";
            // The realtime echo delivers the real poll message; nothing else to do.
        }
        catch (Exception ex)
        {
            _pendingMessages.Remove(pending);
            ApplyMessageDelta(_messages);
            StatusText = "Poll was not created: " + ex.Message;
        }
    }

    private void ClearComposer()
    {
        _replyingTo = null;
        _editingMessage = null;
        HasComposerContext = false;
        ComposerContextTitle = string.Empty;
        ComposerContextText = string.Empty;
        OnPropertyChanged(nameof(CanSend));
    }

    private void SetReplyTarget(ChatMessage message)
    {
        CloseMessageMenu();
        if (message.Id.StartsWith("local:", StringComparison.Ordinal)) return;
        _replyingTo = message;
        _editingMessage = null;
        ComposerContextTitle = "Replying to " + SenderName(message);
        ComposerContextText = Shorten(MessageDisplayText(message), 140);
        HasComposerContext = true;
        _window.FocusMessageBox();
    }

    private void BeginEdit(ChatMessage message)
    {
        CloseMessageMenu();
        if (message.Id.StartsWith("local:", StringComparison.Ordinal) || message.IsVoice || message.ParsePoll() is not null)
            return;
        _editingMessage = message;
        _replyingTo = null;
        ComposerContextTitle = "Editing message";
        ComposerContextText = Shorten(MessageDisplayText(message), 140);
        HasComposerContext = true;
        DraftText = message.Text;
        _window.FocusMessageBox();
    }

    private void UpsertMessage(ChatMessage updated)
    {
        for (int i = 0; i < _messages.Count; i++)
        {
            if (_messages[i].Id == updated.Id)
            {
                _messages = _messages.Select(m => m.Id == updated.Id ? updated : m).ToList();
                RenderMessages();
                return;
            }
        }
        _messages = _messages.Append(updated).ToList();
        RenderMessages();
    }

    // ---------- Attachments, media and voice ----------

    private async Task AttachFileAsync()
    {
        // Media picker: the dialog filters to images and videos.
        string? path = await _window.PickFileAsync(audioOnly: false, mediaOnly: true);
        if (path is null) return;
        await SendFileAsync(path);
    }

    private async Task AttachDocumentAsync()
    {
        // Document picker: no filter — every file type is allowed (doc, zip, exe…).
        string? path = await _window.PickFileAsync(audioOnly: false);
        if (path is null) return;
        await SendFileAsync(path);
    }

    private async Task SendFileAsync(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        string kind = new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp" }.Contains(ext) ? "photo"
            : new[] { ".mp4", ".webm", ".mov" }.Contains(ext) ? "video" : "file";
        await UploadFileAsync(path, kind);
    }

    private async Task AttachVoiceAsync()
    {
        string? path = await _window.PickFileAsync(audioOnly: true);
        if (path is null) return;
        if (SelectedChat is null) return;

        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(path);
            string mime = VoiceAudioCache.MimeForUrl(path);
            string ext = Path.GetExtension(path);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".webm";
            StatusText = "Sending voice message…";
            ChatMessage sent = await _api.SendVoiceAsync(SelectedChat.Model.Id, bytes, "voice" + ext, mime, 0, _replyingTo?.Id);
            ClearComposer();
            if (_messages.All(m => m.Id != sent.Id))
                _messages = _messages.Append(sent).ToList();
            ApplyMessageDelta(_messages);
            StatusText = "Voice message sent.";
        }
        catch (Exception ex)
        {
            StatusText = "Voice upload failed: " + ex.Message;
        }
    }

    // ---------- In-app voice recorder / player ----------

    public async Task BeginVoiceRecordingAsync()
    {
        if (_voiceRecording || SelectedChat is null) return;
        _voiceHoldActive = true;
        try
        {
            if (!await EnsureMicrophonePermissionAsync("GoPing needs microphone access to record a voice message."))
            {
                _voiceHoldActive = false;
                StatusText = "Microphone access denied.";
                return;
            }

            await EnsureVoiceRecorderReadyAsync();
            if (!_voiceHoldActive) return;

            _voiceRecordTcs = new TaskCompletionSource<VoiceRecordingResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _voiceRecording = true;
            _voiceRecordingStartedAt = DateTime.UtcNow;
            VoiceRecordingText = "0:00";
            ResetVoiceLevels();
            IsRecordingVoice = true;
            _voiceRecordTimer.Start();
            AppLog.Info("Voice: starting recorder");
            await RunVoiceScriptAsync("window.voiceRecorder && window.voiceRecorder.start();");
            if (!_voiceHoldActive) _ = StopAndSendVoiceAsync();
        }
        catch (Exception ex)
        {
            _voiceHoldActive = false;
            SetVoiceRecordingUi(false);
            StatusText = "Voice recording failed: " + ex.Message;
            AppLog.Error("Voice recording failed: " + ex.Message);
        }
    }

    public async Task ReleaseVoiceRecordingAsync()
    {
        _voiceHoldActive = false;
        if (_voiceRecording) await StopAndSendVoiceAsync();
    }

    private async Task EnsureVoiceRecorderReadyAsync()
    {
        if (_voiceRecorderReady || _voiceRecorderInitializing) return;
        if (VoiceRecorderWebViewFactory is null)
            throw new InvalidOperationException("Voice recorder is unavailable.");
        _voiceRecorderInitializing = true;
        try
        {
            if (_voiceRecorder is null)
            {
                _voiceRecorder = VoiceRecorderWebViewFactory();
                _voiceRecorder.WebMessageReceived += OnVoiceRecorderMessage;
            }

            string assets = Path.Combine(AppContext.BaseDirectory, "Assets");
            if (!File.Exists(Path.Combine(assets, "voice", "recorder.html")))
                throw new FileNotFoundException("recorder.html is missing.", Path.Combine(assets, "voice", "recorder.html"));

            _voiceAssetServer ??= new LoopbackAssetServer(assets);
            await _voiceAssetServer.StartAsync();

            var navigated = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Action onNavigated = () => navigated.TrySetResult(true);
            _voiceRecorder.NavigationCompleted += onNavigated;
            try
            {
                _voiceRecorder.Navigate(new Uri(_voiceAssetServer.BaseUri, "voice/recorder.html"));
                await navigated.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                _voiceRecorder.NavigationCompleted -= onNavigated;
            }

            // NavigationCompleted can fire before the page's inline scripts finish.
            // Poll quietly here instead of logging expected "no page loaded" errors.
            for (int i = 0; i < 40; i++)
            {
                string? result = await RunVoiceScriptAsync(
                    "!!(window.voiceRecorder && window.voiceRecorder.start)", logErrors: false);
                if (result is not null && result.Contains("true", StringComparison.OrdinalIgnoreCase))
                {
                    _voiceRecorderReady = true;
                    AppLog.Info("Voice: recorder ready on " + _voiceAssetServer.BaseUri);
                    return;
                }
                await Task.Delay(50);
            }
            throw new InvalidOperationException("Voice recorder did not initialize.");
        }
        finally
        {
            _voiceRecorderInitializing = false;
        }
    }

    private async Task<string?> RunVoiceScriptAsync(string script, bool logErrors = true)
    {
        if (_voiceRecorder is null) return null;
        try
        {
            return await _voiceRecorder.InvokeScriptAsync(script);
        }
        catch (Exception ex)
        {
            if (logErrors) AppLog.Error("Voice script failed: " + ex.Message);
            return null;
        }
    }

    // ---------- расшифровка голосовых (Vosk на сервере) ----------

    /// <summary>Расшифровать голосовое: voice-WebView рендерит WAV 16 кГц моно,
    /// сервер распознаёт офлайн-движком Vosk (русский + английский).</summary>
    public async Task RequestTranscriptAsync(MessageViewModel target)
    {
        if (target is null || target.IsTranscriptBusy) return;
        try
        {
            target.SetTranscriptBusy(true);

            VoicePayload? voice = target.Model.ParseVoice();
            string? remoteUrl = voice?.Url
                ?? (target.IsAudioAttachment && target.Model.ParseMedia() is MediaPayload audio ? audio.Url : null);
            if (remoteUrl is null)
            {
                target.SetTranscriptEmpty();
                return;
            }

            byte[] bytes = target.LocalMediaPath is { } localPath && File.Exists(localPath)
                ? await File.ReadAllBytesAsync(localPath)
                : await _voiceCache.GetAsync(ResolveMediaUrl(remoteUrl));

            await EnsureVoiceRecorderReadyAsync();

            // Движок распознавания: voice-WebView рендерит WAV 16 кГц моно.
            ApiClient.VoiceTranscriptResult? engineResult = null;
            try
            {
                var pendingWav = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                _transcriptWavRequests[target.Id] = pendingWav;
                string renderScript = "window.voiceTranscriber && window.voiceTranscriber.renderWav("
                    + JsonSerializer.Serialize(new { id = target.Id, base64 = Convert.ToBase64String(bytes) })
                    + ");";
                await RunVoiceScriptAsync(renderScript);
                Task wavTimeout = Task.Delay(TimeSpan.FromSeconds(45));
                Task wavFinished = await Task.WhenAny(pendingWav.Task, wavTimeout);
                byte[] wav = wavFinished == pendingWav.Task ? await pendingWav.Task : Array.Empty<byte>();
                if (wav.Length > 0)
                    engineResult = await _api.RecognizeVoiceAsync(target.Id, wav);
            }
            catch (Exception engineEx)
            {
                AppLog.Error("Voice speech engine failed: " + engineEx.Message);
            }
            finally
            {
                _transcriptWavRequests.Remove(target.Id);
            }

            if (engineResult is { } engine && (!string.IsNullOrWhiteSpace(engine.Text) || engine.Source == "engine"))
            {
                // Движок ответил (текст или честное «тишина/не разобрал») — это и есть результат.
                target.SetTranscript(engine.Text, string.IsNullOrWhiteSpace(engine.Text) ? "none" : engine.Source);
            }
            else
            {
                target.SetTranscriptEmpty();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Voice transcript failed: " + ex.Message);
            target.SetTranscriptEmpty();
        }
        finally
        {
            target.SetTranscriptBusy(false);
        }
    }

    private async Task StopAndSendVoiceAsync()
    {
        if (!_voiceRecording) return;
        try
        {
            await RunVoiceScriptAsync("window.voiceRecorder && window.voiceRecorder.stop();");
            TaskCompletionSource<VoiceRecordingResult>? tcs = _voiceRecordTcs;
            if (tcs is null)
            {
                SetVoiceRecordingUi(false);
                return;
            }

            VoiceRecordingResult result = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
            _voiceRecordTcs = null;
            SetVoiceRecordingUi(false);
            if (!result.Ok)
            {
                if (!string.IsNullOrWhiteSpace(result.Error)) StatusText = result.Error;
                return;
            }
            // A few seconds of quiet Opus audio can still be under 1 KB. Only reject
            // empty recordings instead of throwing away valid short notes.
            if (result.Bytes.Length < 200)
            {
                StatusText = "Too short — hold the mic button to record.";
                return;
            }

            await SendVoiceMessageAsync(result.Bytes, result.Mime, result.DurationSec);
            AppLog.Info($"Voice: sent {result.Bytes.Length} bytes, {result.DurationSec}s");
        }
        catch (Exception ex)
        {
            SetVoiceRecordingUi(false);
            StatusText = "Voice send failed: " + ex.Message;
            AppLog.Error("Voice send failed: " + ex.Message);
        }
    }

    private async Task CancelVoiceRecordingAsync()
    {
        _voiceHoldActive = false;
        TaskCompletionSource<VoiceRecordingResult>? tcs = _voiceRecordTcs;
        _voiceRecordTcs = null;
        tcs?.TrySetResult(new VoiceRecordingResult(false, Array.Empty<byte>(), "audio/webm", 0, null));
        SetVoiceRecordingUi(false);
        await RunVoiceScriptAsync("window.voiceRecorder && window.voiceRecorder.cancel();");
        StatusText = "Voice recording cancelled.";
    }

    private void SetVoiceRecordingUi(bool active)
    {
        _voiceRecording = active;
        IsRecordingVoice = active;
        _voiceRecordTimer.Stop();
        if (!active) ResetVoiceLevels();
    }

    private void ResetVoiceLevels()
    {
        for (int i = 0; i < _voiceLevels.Count; i++) _voiceLevels[i] = 4;
    }

    private static string FormatVoiceDuration(int seconds)
        => $"{seconds / 60}:{seconds % 60:00}";

    private async Task SendVoiceMessageAsync(byte[] bytes, string mime, int durationSec)
    {
        ChatViewModel? chat = SelectedChat;
        if (chat is null) return;
        string chatId = chat.Model.Id;
        string extension = mime.Contains("ogg", StringComparison.OrdinalIgnoreCase) ? ".ogg"
            : mime.Contains("mp4", StringComparison.OrdinalIgnoreCase) ? ".m4a"
            : mime.Contains("wav", StringComparison.OrdinalIgnoreCase) ? ".wav"
            : mime.Contains("mpeg", StringComparison.OrdinalIgnoreCase) ? ".mp3"
            : ".webm";

        var pending = new ChatMessage(
            "local:voice-" + (++_pendingSequence),
            chatId,
            new ChatMessageSender(_user.Id, _user.Username, _user.Nickname, _user.AvatarUrl),
            "{\"path\":\"\",\"durationSec\":" + Math.Max(1, durationSec).ToString(CultureInfo.InvariantCulture) + "}",
            string.Empty,
            DateTimeOffset.UtcNow,
            _replyingTo is null ? null : new ReplyPreview(
                _replyingTo.Id, Shorten(MessageDisplayText(_replyingTo), 120), SenderName(_replyingTo)),
            "sending",
            null,
            "voice");

        _pendingMessages.Add(pending);
        RenderMessages();
        try
        {
            ChatMessage sent = await _api.SendVoiceAsync(
                chatId, bytes, "voice" + extension, mime, Math.Max(1, durationSec), _replyingTo?.Id);
            _pendingMessages.Remove(pending);
            UpsertMessage(sent);
            ClearComposer();
            StatusText = "Voice message sent.";
        }
        catch
        {
            _pendingMessages.Remove(pending);
            RenderMessages();
            throw;
        }
    }

    /// <summary>Handles messages posted by Assets/voice/recorder.js.</summary>
    private void OnVoiceRecorderMessage(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            JsonDocument? inner = null;
            try
            {
                if (root.ValueKind == JsonValueKind.String)
                {
                    inner = JsonDocument.Parse(root.GetString() ?? string.Empty);
                    root = inner.RootElement;
                }

                string type = ReadString(root, "type") ?? string.Empty;
                if (type.StartsWith("voice:", StringComparison.OrdinalIgnoreCase))
                {
                    HandleVoicePlaybackMessage(root, type);
                    return;
                }

                switch (type.ToLowerInvariant())
                {
                    case "recorded":
                    {
                        string base64 = ReadString(root, "base64") ?? string.Empty;
                        string mime = ReadString(root, "mime") ?? "audio/webm";
                        int duration = root.TryGetProperty("durationSec", out JsonElement d)
                            && d.TryGetInt32(out int parsed) ? parsed : 0;
                        byte[] bytes = string.IsNullOrWhiteSpace(base64) ? Array.Empty<byte>() : Convert.FromBase64String(base64);
                        TaskCompletionSource<VoiceRecordingResult>? tcs = _voiceRecordTcs;
                        _voiceRecordTcs = null;
                        tcs?.TrySetResult(new VoiceRecordingResult(
                            bytes.Length > 0, bytes, mime, duration,
                            bytes.Length > 0 ? null : "Empty recording."));
                        break;
                    }
                    case "error":
                    {
                        string error = ReadString(root, "error") ?? "Recording failed.";
                        TaskCompletionSource<VoiceRecordingResult>? tcs = _voiceRecordTcs;
                        _voiceRecordTcs = null;
                        tcs?.TrySetResult(new VoiceRecordingResult(false, Array.Empty<byte>(), "audio/webm", 0, error));
                        if (tcs is null) AppLog.Error("Voice: " + error);
                        break;
                    }
                    case "cancelled":
                    {
                        TaskCompletionSource<VoiceRecordingResult>? tcs = _voiceRecordTcs;
                        _voiceRecordTcs = null;
                        tcs?.TrySetResult(new VoiceRecordingResult(false, Array.Empty<byte>(), "audio/webm", 0, null));
                        break;
                    }
                    case "transcript:wav":
                    {
                        // WAV 16 кГц для серверного движка распознавания.
                        string wavId = ReadString(root, "id") ?? string.Empty;
                        string wavBase64 = ReadString(root, "wavBase64") ?? string.Empty;
                        byte[] wav = string.IsNullOrWhiteSpace(wavBase64)
                            ? Array.Empty<byte>()
                            : Convert.FromBase64String(wavBase64);
                        if (_transcriptWavRequests.TryGetValue(wavId, out TaskCompletionSource<byte[]>? pendingWav))
                        {
                            _transcriptWavRequests.Remove(wavId);
                            pendingWav.TrySetResult(wav);
                        }
                        break;
                    }
                    case "level":
                    {
                        if (DateTime.UtcNow - _lastVoiceWaveAt < TimeSpan.FromMilliseconds(100)) break;
                        _lastVoiceWaveAt = DateTime.UtcNow;
                        if (!root.TryGetProperty("bands", out JsonElement bands)
                            || bands.ValueKind != JsonValueKind.Array) break;
                        int index = 0;
                        foreach (JsonElement band in bands.EnumerateArray())
                        {
                            if (index >= _voiceLevels.Count) break;
                            double value = band.ValueKind == JsonValueKind.Number && band.TryGetDouble(out double v)
                                ? Math.Clamp(v, 0, 1) : 0;
                            _voiceLevels[index] = 4 + value * 20;
                            index++;
                        }
                        break;
                    }
                    case "started":
                        AppLog.Info("Voice: recording started");
                        break;
                }
            }
            finally
            {
                inner?.Dispose();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Voice message parse failed: " + ex.Message);
        }
    }

    private void HandleVoicePlaybackMessage(JsonElement root, string type)
    {
        // recorder.js tags every event with the note id; ignore leftovers from
        // a note that was stopped or replaced by a newer one.
        if (!IsCurrentVoiceEvent(root)) return;

        if (string.Equals(type, "voice:meta", StringComparison.OrdinalIgnoreCase))
        {
            _voiceProgressTimer.Stop();
            UpdateVoicePlaybackProgress(_voicePositionSec, ReadDouble(root, "duration"));
            return;
        }

        if (string.Equals(type, "voice:time", StringComparison.OrdinalIgnoreCase))
        {
            double time = ReadDouble(root, "time");
            double duration = ReadDouble(root, "duration");
            // timeupdate fires much more often than the UI needs; coalesce into
            // a single paint every 120 ms.
            _pendingVoiceTime = time;
            _pendingVoiceDuration = duration;
            if (!_voiceProgressTimer.IsEnabled) _voiceProgressTimer.Start();
            if (_activeVoiceMessageId is not null && duration > 0 && time >= duration * 0.9)
                MarkVoiceListened(_activeVoiceMessageId);
            return;
        }

        if (string.Equals(type, "voice:state", StringComparison.OrdinalIgnoreCase))
        {
            if (root.TryGetProperty("playing", out JsonElement playing)
                && (playing.ValueKind == JsonValueKind.True || playing.ValueKind == JsonValueKind.False))
                SetVoicePlaying(playing.ValueKind == JsonValueKind.True);
            return;
        }

        if (string.Equals(type, "voice:ended", StringComparison.OrdinalIgnoreCase))
        {
            HandleVoiceEnded();
            return;
        }

        if (string.Equals(type, "voice:error", StringComparison.OrdinalIgnoreCase))
        {
            string error = ReadString(root, "error") ?? "Voice playback failed.";
            AppLog.Error("Voice playback: " + error);
            StatusText = "Voice playback failed: " + error;
            _ = StopVoiceAsync();
        }
    }

    private bool IsCurrentVoiceEvent(JsonElement root)
    {
        string? id = ReadString(root, "id");
        return string.IsNullOrEmpty(id)
            || string.Equals(id, _activeVoiceMessageId, StringComparison.OrdinalIgnoreCase);
    }

    private static double ReadDouble(JsonElement root, string name)
        => root.TryGetProperty(name, out JsonElement node)
           && node.ValueKind == JsonValueKind.Number
           && node.TryGetDouble(out double value)
            ? value
            : 0;

    private void MarkVoiceListened(string messageId)
    {
        _listenedVoices.Add(messageId);
        ForEachVoiceMessage(messageId, message => message.MarkListened());
    }

    private void ForEachVoiceMessage(string messageId, Action<MessageViewModel> action)
    {
        foreach (MessageViewModel message in Messages)
            if (string.Equals(message.Id, messageId, StringComparison.OrdinalIgnoreCase)) action(message);
        foreach (MessageViewModel message in PinnedMessages)
            if (string.Equals(message.Id, messageId, StringComparison.OrdinalIgnoreCase)) action(message);
    }

    private async Task UploadFileAsync(string path, string kind)
    {
        ChatViewModel? chat = SelectedChat;
        if (chat is null)
        {
            StatusText = "Select a chat first.";
            return;
        }

        string chatId = chat.Model.Id;
        try
        {
            long length = new FileInfo(path).Length;
            if (_settings.MaxFileBytes > 0 && length > _settings.MaxFileBytes)
            {
                StatusText = $"File is too large. Limit is {_settings.MaxFileBytes / (1024 * 1024)} MB.";
                return;
            }

            string name = Path.GetFileName(path);
            string mime = MimeForPath(path);
            string localUrl = new Uri(Path.GetFullPath(path)).AbsoluteUri;
            string payload = JsonSerializer.Serialize(new
            {
                url = localUrl,
                fileName = name,
                sizeBytes = length,
                mime,
                kind
            });
            ChatMessage? reply = _replyingTo;
            var pending = new ChatMessage(
                "local:upload-" + (++_pendingSequence),
                chatId,
                new ChatMessageSender(_user.Id, _user.Username, _user.Nickname, _user.AvatarUrl),
                payload,
                string.Empty,
                DateTimeOffset.UtcNow,
                reply is null ? null : new ReplyPreview(reply.Id, Shorten(MessageDisplayText(reply), 120), SenderName(reply)),
                "uploading");

            _pendingMessages.Add(pending);
            RenderMessages();
            IsUploading = true;
            UploadProgress = 0;
            StatusText = $"Uploading {name}… 0%";

            var progress = new Progress<double>(p =>
            {
                double ratio = Math.Clamp(p / 100.0, 0, 1);
                UploadProgress = ratio * 100;
                UpdateUploadProgress(pending.Id, ratio);
                StatusText = $"Uploading {name}… {ratio:P0}";
            });
            ChatMessage sent = await new MediaUploadService(_api).UploadAsync(
                chatId, path, kind, _settings.MaxFileBytes, progress);
            _pendingMessages.Remove(pending);
            // Render the server's message immediately — no history re-fetch.
            if (_messages.All(m => m.Id != sent.Id))
                _messages = _messages.Append(sent).ToList();
            ApplyMessageDelta(_messages);
            ClearComposer();
            StatusText = "File sent.";
        }
        catch (Exception ex)
        {
            RemovePendingUpload();
            StatusText = "Upload failed: " + ex.Message;
            AppLog.Error("Media upload failed: " + ex.Message);
        }
        finally
        {
            IsUploading = false;
            UploadProgress = 0;
        }
    }

    private void UpdateUploadProgress(string messageId, double ratio)
    {
        foreach (MessageViewModel message in Messages)
        {
            if (message.Model.Id == messageId) message.SetUploadProgress(ratio);
        }
    }

    private void RemovePendingUpload()
    {
        for (int i = _pendingMessages.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_pendingMessages[i].Status, "uploading", StringComparison.OrdinalIgnoreCase))
                _pendingMessages.RemoveAt(i);
        }
        RenderMessages();
    }

    private static string MimeForPath(string path)
        => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            ".avi" => "video/x-msvideo",
            ".mp3" => "audio/mpeg",
            ".ogg" => "audio/ogg",
            ".wav" => "audio/wav",
            ".m4a" => "audio/mp4",
            ".pdf" => "application/pdf",
            ".zip" => "application/zip",
            _ => "application/octet-stream"
        };

    private async Task ToggleVoicePlayAsync(MessageViewModel target, double from = 0)
    {
        if (target.IsUploading)
        {
            StatusText = "Still uploading…";
            return;
        }
        // Audio attachments (mp3, wav, ...) play through the same voice pipeline.
        VoicePayload? voice = target.Model.ParseVoice();
        string? remoteUrl;
        if (voice is not null) remoteUrl = voice.Url;
        else if (target.IsAudioAttachment && target.Model.ParseMedia() is MediaPayload audio)
            remoteUrl = audio.Url;
        else
        {
            StatusText = "Voice message is unavailable.";
            return;
        }

        // Auto-download off: fetch the audio first, showing progress on the bubble.
        if (target.LocalMediaPath is null && !_settings.AutoDownloadMedia
            && (voice is not null || target.NeedsDownload))
        {
            bool downloaded = await DownloadMediaAsync(target);
            if (!downloaded) return;
        }

        string url = ResolveMediaUrl(remoteUrl);
        if (string.IsNullOrWhiteSpace(url)) return;

        try
        {
            if (string.Equals(_activeVoiceMessageId, target.Id, StringComparison.OrdinalIgnoreCase))
            {
                if (_voicePlaying)
                {
                    await RunVoiceScriptAsync("window.voicePlayer && window.voicePlayer.pause();");
                    SetVoicePlaying(false);
                    StatusText = "Voice note paused.";
                }
                else
                {
                    await RunVoiceScriptAsync("window.voicePlayer && window.voicePlayer.resume();");
                    SetVoicePlaying(true);
                    StatusText = "Playing voice note…";
                }
                return;
            }

            await StopVoiceAsync();
            byte[] bytes = target.LocalMediaPath is { } localPath && File.Exists(localPath)
                ? await File.ReadAllBytesAsync(localPath)
                : await _voiceCache.GetAsync(url);
            await EnsureVoiceRecorderReadyAsync();

            _activeVoiceMessageId = target.Id;
            _voicePositionSec = Math.Max(0, from);
            _voiceDurationSec = 0;
            _pendingVoiceTime = _voicePositionSec;
            _pendingVoiceDuration = 0;
            ForEachVoiceMessage(target.Id, message =>
            {
                message.SetVoiceProgress(_voicePositionSec, message.VoiceFallbackDurationSec);
                message.SetVoiceActive(true);
            });
            SetVoicePlaying(true);

            var payload = new
            {
                id = target.Id,
                base64 = Convert.ToBase64String(bytes),
                mime = VoiceAudioCache.MimeForUrl(url),
                rate = GetVoiceSpeed(),
                from = _voicePositionSec
            };
            string script = "window.voicePlayer && window.voicePlayer.play(" +
                JsonSerializer.Serialize(payload) + ");";
            await RunVoiceScriptAsync(script);
            StatusText = "Playing voice note…";
        }
        catch (Exception ex)
        {
            StatusText = "Voice playback failed: " + ex.Message;
            AppLog.Error("Voice playback failed: " + ex.Message);
            await StopVoiceAsync();
        }
    }

    private async Task StartVoiceAtAsync(MessageViewModel target, double seconds)
    {
        try
        {
            await ToggleVoicePlayAsync(target, seconds);
        }
        finally
        {
            _voiceStartPending = false;
        }
    }

    private async Task StopVoiceAsync()
    {
        _voiceProgressTimer.Stop();
        try { await RunVoiceScriptAsync("window.voicePlayer && window.voicePlayer.stop();"); }
        catch (Exception ex) { AppLog.Error("Voice stop failed: " + ex.Message); }

        string? previous = _activeVoiceMessageId;
        if (previous is not null)
            ForEachVoiceMessage(previous, message => message.ResetVoicePlayback());

        _activeVoiceMessageId = null;
        _voicePlaying = false;
        _voicePositionSec = 0;
        _voiceDurationSec = 0;
        _pendingVoiceTime = 0;
        _pendingVoiceDuration = 0;
    }

    private void SetVoicePlaying(bool playing)
    {
        _voicePlaying = playing;
        if (_activeVoiceMessageId is not null)
            ForEachVoiceMessage(_activeVoiceMessageId, message => message.SetVoicePlaying(playing));
    }

    private void UpdateVoicePlaybackProgress(double position, double duration)
    {
        _voicePositionSec = Math.Max(0, position);
        if (duration > 0) _voiceDurationSec = duration;
        if (_activeVoiceMessageId is null) return;

        double total = _voiceDurationSec > 0 ? _voiceDurationSec : 0;
        if (total <= 0)
        {
            foreach (MessageViewModel message in Messages)
            {
                if (string.Equals(message.Id, _activeVoiceMessageId, StringComparison.OrdinalIgnoreCase))
                {
                    total = message.VoiceFallbackDurationSec;
                    break;
                }
            }
        }
        ForEachVoiceMessage(_activeVoiceMessageId, message => message.SetVoiceProgress(_voicePositionSec, total));
    }

    private void SeekVoice(MessageViewModel target, double ratio)
    {
        ratio = Math.Clamp(ratio, 0, 1);
        bool active = string.Equals(_activeVoiceMessageId, target.Id, StringComparison.OrdinalIgnoreCase);
        double total = active && _voiceDurationSec > 0 ? _voiceDurationSec : target.VoiceFallbackDurationSec;
        if (total <= 0) return;

        double seconds = ratio * total;
        target.SetVoiceProgress(seconds, total);

        if (!active)
        {
            // Dragging an inactive note starts it from the dropped point.
            if (_voiceStartPending) return;
            _voiceStartPending = true;
            _ = StartVoiceAtAsync(target, seconds);
            return;
        }

        _voicePositionSec = seconds;
        _pendingVoiceTime = seconds;
        _ = RunVoiceScriptAsync("window.voicePlayer && window.voicePlayer.seek(" +
            seconds.ToString("0.###", CultureInfo.InvariantCulture) + ");");
    }

    private void HandleVoiceEnded()
    {
        string? finished = _activeVoiceMessageId;
        if (finished is not null) MarkVoiceListened(finished);
        _ = StopVoiceAsync();
    }

    private double GetVoiceSpeed()
    {
        double speed = _settings.VoiceSpeed;
        return VoiceSpeeds.Any(value => Math.Abs(value - speed) < 0.01) ? speed : 1;
    }

    private static string FormatVoiceSpeed(double speed)
        => speed.ToString("0.##", CultureInfo.InvariantCulture) + "x";

    private void CycleVoiceSpeed()
    {
        double current = GetVoiceSpeed();
        int index = Array.FindIndex(VoiceSpeeds, value => Math.Abs(value - current) < 0.01);
        if (index < 0) index = 0;
        double next = VoiceSpeeds[(index + 1) % VoiceSpeeds.Length];

        _settings.VoiceSpeed = next;
        AppSettingsStore.Save(_settings);

        string label = FormatVoiceSpeed(next);
        foreach (MessageViewModel message in Messages) message.SetVoiceSpeedLabel(label);
        foreach (MessageViewModel message in PinnedMessages) message.SetVoiceSpeedLabel(label);

        // Speed is global: apply it to whatever is currently playing.
        if (!string.IsNullOrEmpty(_activeVoiceMessageId))
            _ = RunVoiceScriptAsync("window.voicePlayer && window.voicePlayer.setRate(" +
                next.ToString("0.##", CultureInfo.InvariantCulture) + ");");
    }

    private async void OpenMedia(MessageViewModel target)
    {
        MediaPayload? media = target.Model.ParseMedia();
        if (media is null || !IsMediaKind(media.Kind)) return;
        // While the card still shows its loading spinner the media isn't cached yet;
        // opening the preview would sit on a frozen gray frame. A failed thumbnail
        // still allows opening — the preview downloads the file itself.
        if (target.IsUploading) return;
        // Auto-download off: the first tap downloads the content, the card shows
        // the progress; the preview opens once it is on disk.
        if (target.NeedsDownload)
        {
            _ = DownloadMediaAsync(target);
            return;
        }
        if (target.IsMediaLoading) return;

        _activeMedia = media;
        _activeMediaUrl = ResolveMediaUrl(media.Url);
        PreviewCaption = media.FileName + " · " + FormatSize(media.SizeBytes);
        PreviewBitmap = null;
        _previewLoadFailed = false;
        OnPropertyChanged(nameof(PreviewIsFallback));
        bool video = target.IsVideo;
        PreviewIsVideo = video;
        PreviewIsImage = !video;
        PreviewIsLoading = true;
        IsMediaPreviewOpen = true;
        // Safety net: never leave the blocking spinner up for more than 8 seconds.
        _previewLoadingSafetyTimer?.Stop();
        _previewLoadingSafetyTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(8), DispatcherPriority.Background,
            (_, _) =>
            {
                _previewLoadingSafetyTimer!.Stop();
                PreviewIsLoading = false;
            });
        _previewLoadingSafetyTimer.Start();

        try
        {
            // Play and decode from a local cached file. Remote URLs can be CORS-blocked
            // inside the WebView and file:// URLs cannot be fetched by HttpClient.
            string localPath = await EnsureActiveMediaFileAsync();
            target.SetDownloaded(localPath);
            string localUrl = new Uri(localPath).AbsoluteUri;
            if (!IsMediaPreviewOpen) return;

            if (video)
            {
                PreviewPositionText = "0:00";
                PreviewDurationText = "0:00";
                PreviewSeekValue = 0;
                PreviewVolume = 1;
                PreviewSpeedText = "1×";
                _previewDurationSeconds = 0;
                // Native LibVLC playback from the cached local file.
                NativeVideoPlayer player = EnsureVideoPlayer();
                player.SetVolumePercent(PreviewVolume * 100);
                player.Play(localPath);
                PreviewIsPlaying = player.IsPlaying;
            }
            else
            {
                await LoadPreviewAsync(localUrl);
            }
        }
        catch (Exception ex)
        {
            _previewLoadFailed = true;
            PreviewIsLoading = false;
            OnPropertyChanged(nameof(PreviewIsFallback));
            StatusText = "Could not open media: " + ex.Message;
            AppLog.Error("Media preview failed: " + ex.Message);
        }
    }

    private async Task LoadPreviewAsync(string url)
    {
        try
        {
            Bitmap? bitmap = await LoadBitmapFromUrlAsync(url, 1920);
            if (!IsMediaPreviewOpen || !PreviewIsImage) return;
            PreviewBitmap = bitmap;
            _previewLoadFailed = bitmap is null;
            PreviewIsLoading = false;
            OnPropertyChanged(nameof(PreviewIsFallback));
            if (bitmap is null) StatusText = "Preview could not decode this image.";
        }
        catch (Exception ex)
        {
            _previewLoadFailed = true;
            PreviewIsLoading = false;
            OnPropertyChanged(nameof(PreviewIsFallback));
            StatusText = "Preview failed: " + ex.Message;
        }
    }

    private void CloseMediaPreview()
    {
        if (PreviewIsVideo)
        {
            _videoPlayer?.Stop();
            PreviewIsPlaying = false;
        }
        IsMediaPreviewOpen = false;
        PreviewBitmap = null;
        _previewLoadFailed = false;
        PreviewIsLoading = false;
        OnPropertyChanged(nameof(PreviewIsFallback));
        _activeMedia = null;
        _activeMediaUrl = null;
    }

    private async Task SaveMediaAsync()
    {
        if (_activeMedia is null || _activeMediaUrl is null) return;
        string? destination = await _window.PickSavePathAsync(_activeMedia.FileName);
        if (destination is null) return;
        try
        {
            string source = await EnsureActiveMediaFileAsync();
            File.Copy(source, destination, true);
            StatusText = "Saved to " + destination;
            CloseMediaPreview();
        }
        catch (Exception ex)
        {
            StatusText = "Save failed: " + ex.Message;
        }
    }

    private async Task OpenMediaExternallyAsync()
    {
        if (_activeMedia is null || _activeMediaUrl is null) return;
        try
        {
            string path = await EnsureActiveMediaFileAsync();
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText = "Could not open media: " + ex.Message;
        }
    }

    private async Task OpenFolderAsync()
    {
        if (_activeMedia is null || _activeMediaUrl is null) return;
        try
        {
            string path = await EnsureActiveMediaFileAsync();
            string folder = Path.GetDirectoryName(path) ?? MediaImageService.DownloadsDirectory;
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            StatusText = "Opened folder " + folder;
        }
        catch (Exception ex)
        {
            StatusText = "Could not open folder: " + ex.Message;
        }
    }

    private async Task<string> EnsureActiveMediaFileAsync()
    {
        string url = _activeMediaUrl!;
        string fileName = _activeMedia!.FileName;
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) && parsed.IsFile)
            return parsed.LocalPath;

        string? cached = _images.TryGetCachedFilePath(url, fileName);
        if (cached is not null) return cached;

        var progress = new Progress<double>(p => UploadProgress = p);
        try
        {
            return await _images.DownloadToFileAsync(url, fileName, progress);
        }
        finally
        {
            UploadProgress = 0;
        }
    }

    /// <summary>Creates the LibVLC player on first use and keeps its surface bound.</summary>
    private NativeVideoPlayer EnsureVideoPlayer()
    {
        if (_videoPlayer is not null) return _videoPlayer;
        _videoPlayer = new NativeVideoPlayer();
        _videoPlayer.Loop = _previewLoopEnabled;
        _videoPlayer.PlayStateChanged += isPlaying =>
        {
            PreviewIsPlaying = isPlaying;
            // First frames arrived — hide the preview loading spinner.
            if (isPlaying) PreviewIsLoading = false;
        };
        // Belt and braces: the first rendered frame is the real "it's visible" signal.
        _videoPlayer.FrameInvalidated += () => PreviewIsLoading = false;
        _videoPlayer.DurationSecondsChanged += seconds =>
        {
            _previewDurationSeconds = seconds;
            PreviewDurationText = FormatDuration((int)seconds);
        };
        // VLC's TimeChanged fires at second granularity; a fast UI timer reads the
        // millisecond position so the seek slider moves smoothly instead of jumping.
        _seekTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Background,
            (_, _) =>
            {
                if (_videoPlayer is null || _previewDurationSeconds <= 0) return;
                if (!_videoPlayer.IsPlaying) return;
                double fraction = Math.Clamp(_videoPlayer.CurrentTimeMs / (_previewDurationSeconds * 1000.0), 0, 1);
                _previewSeekValue = fraction * 1000;
                OnPropertyChanged(nameof(PreviewSeekValue));
                PreviewPositionText = FormatDuration((int)Math.Round(fraction * _previewDurationSeconds));
            });
        OnPropertyChanged(nameof(PreviewPlayer));
        return _videoPlayer;
    }

    private void ToggleVideoPlay()
    {
        if (_videoPlayer is null) return;
        _videoPlayer.TogglePlay();
        PreviewIsPlaying = _videoPlayer.IsPlaying;
    }

    /// <summary>Speed button in the player's right-click menu.</summary>
    public void SetVideoSpeed(object? parameter)
    {
        if (!double.TryParse(parameter?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double speed))
            return;
        PreviewSpeedText = speed.ToString(CultureInfo.InvariantCulture) + "×";
        _videoPlayer?.SetRate((float)speed);
    }

    private void CycleMediaSpeed()
    {
        double[] speeds = { 0.75, 1, 1.25, 1.5, 2 };
        double current = double.TryParse(
            PreviewSpeedText.TrimEnd('×', 'x'), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            ? parsed : 1;
        int index = Array.FindIndex(speeds, s => Math.Abs(s - current) < 0.01);
        double next = speeds[(index + 1) % speeds.Length];
        PreviewSpeedText = next.ToString(CultureInfo.InvariantCulture) + "×";
        _videoPlayer?.SetRate((float)next);
    }

    // ---------- Polls, pinning, forwarding, deleting ----------

    private async Task VotePollAsync(MessageViewModel target, string pollId, string optionId)
    {
        if (SelectedChat is null) return;
        try
        {
            PollDto state = await _api.VotePollAsync(SelectedChat.Model.Id, pollId, optionId);
            target.ApplyPollState(state);
            StatusText = "Vote recorded.";
        }
        catch (Exception ex)
        {
            StatusText = "Vote failed: " + ex.Message;
        }
    }

    /// <summary>Ends the poll (creator only) and updates the card in place.</summary>
    public async Task EndPollAsync(MessageViewModel target)
    {
        ParsedPoll? poll = target.Model.ParsePoll();
        if (poll is null || SelectedChat is null) return;
        CloseMessageMenu();
        try
        {
            PollDto state = await _api.ClosePollAsync(SelectedChat.Model.Id, poll.PollId);
            target.ApplyPollState(state);
            StatusText = "Poll ended.";
        }
        catch (Exception ex)
        {
            StatusText = "Could not end the poll: " + ex.Message;
        }
    }

    /// <summary>Withdraws the own vote so the user can pick another option.</summary>
    public async Task WithdrawPollVoteAsync(MessageViewModel target)
    {
        ParsedPoll? poll = target.Model.ParsePoll();
        if (poll is null || SelectedChat is null) return;
        CloseMessageMenu();
        try
        {
            PollDto state = await _api.WithdrawPollVoteAsync(SelectedChat.Model.Id, poll.PollId);
            target.ApplyPollState(state);
            StatusText = "Vote withdrawn — tap an option to vote again.";
        }
        catch (Exception ex)
        {
            StatusText = "Could not withdraw the vote: " + ex.Message;
        }
    }

    public MessageViewModel? MessageMenuTarget => _messageMenuTarget;
    public bool IsMessageMenuOpen => _messageMenuTarget is not null;
    public double MessageMenuX => _messageMenuX;
    public double MessageMenuY => _messageMenuY;
    public bool HasForwardTargets => ForwardTargets.Count > 0;
    public bool IsMessageMenuMain => _messageMenuView == "main";
    public bool IsMessageMenuDelete => _messageMenuView == "delete";
    public bool IsMessageMenuPin => _messageMenuView == "pin";
    public bool IsMessageMenuForward => _messageMenuView == "forward";
    public string MessageMenuHeader => _messageMenuView switch
    {
        "delete" => "DELETE MESSAGE",
        "pin" => "PIN MESSAGE",
        "forward" => "FORWARD MESSAGE",
        _ => "MESSAGE ACTIONS",
    };

    // Matches the web client: the label depends on the message's current pin scope.
    public string MessageMenuPinRemoveLabel =>
        string.Equals(_messageMenuTarget?.Model.PinScope, "chat", StringComparison.Ordinal)
            ? "Unpin for me and peer"
            : "Unpin for me";

    public void OpenMessageMenu(MessageViewModel target, double x, double y)
    {
        _messageMenuTarget = target;
        _messageMenuView = "main";
        _messageMenuX = x;
        _messageMenuY = y;
        OnPropertyChanged(nameof(MessageMenuTarget));
        OnPropertyChanged(nameof(MessageMenuX));
        OnPropertyChanged(nameof(MessageMenuY));
        NotifyMessageMenuChanged();
    }

    public void CloseMessageMenu()
    {
        if (_messageMenuTarget is null) return;
        _messageMenuTarget = null;
        _messageMenuView = "main";
        OnPropertyChanged(nameof(MessageMenuTarget));
        NotifyMessageMenuChanged();
    }

    // ---- Player settings menu (same overlay pattern as the message menu) ----

    private bool _isPlayerMenuOpen;
    private double _playerMenuX;
    private double _playerMenuY;

    public bool IsPlayerMenuOpen { get => _isPlayerMenuOpen; set => SetProperty(ref _isPlayerMenuOpen, value); }
    public double PlayerMenuX { get => _playerMenuX; set => SetProperty(ref _playerMenuX, value); }
    public double PlayerMenuY { get => _playerMenuY; set => SetProperty(ref _playerMenuY, value); }

    public void TestNotification()
    {
        SoundService.Play(AppSound.Notify);
        NotificationService.ShowMessage("Test notification",
            HideMessageTextInNotifications ? "Text" : "This is how new messages will look.");
    }

    private void NotifyMessageMenuChanged()
    {
        OnPropertyChanged(nameof(IsMessageMenuOpen));
        OnPropertyChanged(nameof(HasForwardTargets));
        OnPropertyChanged(nameof(IsMessageMenuMain));
        OnPropertyChanged(nameof(IsMessageMenuDelete));
        OnPropertyChanged(nameof(IsMessageMenuPin));
        OnPropertyChanged(nameof(IsMessageMenuForward));
        OnPropertyChanged(nameof(MessageMenuHeader));
        OnPropertyChanged(nameof(MessageMenuPinRemoveLabel));
    }

    private void SetMessageMenuView(string? view)
    {
        if (_messageMenuTarget is null) return;
        _messageMenuView = view is "delete" or "pin" or "forward" ? view : "main";
        if (_messageMenuView == "forward")
        {
            _forwardingMessage = _messageMenuTarget.Model;
            ForwardTargets.Clear();
            foreach (ChatSummary chat in _allChats.Where(c => c.Id != _messageMenuTarget.Model.ChatId))
                ForwardTargets.Add(new ForwardTargetViewModel(this, chat));
        }
        NotifyMessageMenuChanged();
    }

    private async Task MenuPinAsync(string? scope)
    {
        MessageViewModel? target = _messageMenuTarget;
        if (target is null) return;
        switch (scope)
        {
            case "me":
                await PinAsync(target, pinned: true, scope: "me");
                break;
            case "chat":
                await PinAsync(target, pinned: true, scope: "chat");
                break;
            case "remove":
                await PinAsync(target, pinned: false, scope: target.Model.PinScope);
                break;
        }
    }

    private async Task MenuDeleteAsync(bool forEveryone)
    {
        MessageViewModel? target = _messageMenuTarget;
        if (target is null) return;
        await DeleteAsync(target, forEveryone);
    }

    private void OpenForward(MessageViewModel target)
    {
        _forwardingMessage = target.Model;
        ForwardTargets.Clear();
        foreach (ChatSummary chat in _allChats.Where(c => c.Id != target.Model.ChatId))
            ForwardTargets.Add(new ForwardTargetViewModel(this, chat));
        IsForwardOpen = ForwardTargets.Count > 0;
        if (!IsForwardOpen) StatusText = "There is no other chat to forward to.";
    }

    private async Task ForwardToAsync(ChatSummary target)
    {
        CloseMessageMenu();
        ChatMessage? message = _forwardingMessage;
        IsForwardOpen = false;
        _forwardingMessage = null;
        if (message is null) return;
        try
        {
            await _api.ForwardMessageAsync(target.Id, message.ChatId, message.Id);
            StatusText = "Forwarded to " + target.Title;
            await RefreshChatsAsync(selectFirst: false);
            if (SelectedChat?.Model.Id == target.Id)
                await LoadMessagesAsync(target.Id);
        }
        catch (Exception ex)
        {
            StatusText = "Forward failed: " + ex.Message;
        }
    }

    private async Task PinAsync(MessageViewModel target, bool pinned, string? scope = null)
    {
        CloseMessageMenu();
        ChatMessage message = target.Model;
        if (message.Id.StartsWith("local:", StringComparison.Ordinal)) return;
        scope ??= pinned ? "chat" : message.PinScope;
        if (string.IsNullOrWhiteSpace(scope)) return;
        try
        {
            if (pinned)
                await _api.PinMessageAsync(message.ChatId, message.Id, scope);
            else
                await _api.UnpinMessageAsync(message.ChatId, message.Id, scope);
            await LoadMessagesAsync(message.ChatId);
            StatusText = pinned ? "Message pinned." : "Pin removed.";
        }
        catch (Exception ex)
        {
            StatusText = "Pin failed: " + ex.Message;
        }
    }

    private async Task DeleteAsync(MessageViewModel target, bool? forEveryone = null)
    {
        CloseMessageMenu();
        ChatMessage message = target.Model;
        if (message.Id.StartsWith("local:", StringComparison.Ordinal))
        {
            _pendingMessages.Remove(message);
            RenderMessages();
            return;
        }
        if (!_allowDeleteOthers && message.Sender.Id != _user.Id)
        {
            StatusText = "Deleting others' messages is disabled on this server.";
            return;
        }
        try
        {
            bool everyone = forEveryone ?? message.Sender.Id == _user.Id;
            await _api.DeleteMessageAsync(message.ChatId, message.Id, everyone);
            if (ReferenceEquals(_replyingTo, message) || ReferenceEquals(_editingMessage, message))
                ClearComposer();
            _messageSignature = string.Empty;
            await LoadMessagesAsync(message.ChatId);
        }
        catch (Exception ex)
        {
            StatusText = "Delete failed: " + ex.Message;
        }
    }

    private async Task CopyAsync(MessageViewModel target)
        => await _window.CopyToClipboardAsync(MessageDisplayText(target.Model));

    // ---------- Realtime ----------

    public async Task HandleRealtimeEventAsync(string payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            string type = ReadString(root, "type") ?? string.Empty;
            if (type.StartsWith("call.", StringComparison.Ordinal))
            {
                await HandleCallEventAsync(root, type);
                return;
            }
            if (type == "pong") return;

            if (type == "typing")
            {
                string? chatId = ReadString(root, "chatId");
                if (chatId is not null
                    && chatId == SelectedChat?.Model.Id
                    && !string.Equals(ReadString(root, "userId"), _user.Id, StringComparison.Ordinal))
                {
                    TypingText = "typing…";
                    _ = ClearTypingAfterDelayAsync(chatId);
                }
                return;
            }

            if (type == "limits")
            {
                if (root.TryGetProperty("limits", out JsonElement limitsNode))
                {
                    try
                    {
                        LimitsConfig? limits = JsonSerializer.Deserialize<LimitsConfig>(
                            limitsNode.GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
                        if (limits is not null) ApplyLimits(limits);
                    }
                    catch (JsonException) { }
                }
                return;
            }

            if (type == "presence")
            {
                string? userId = ReadString(root, "userId");
                bool online = root.TryGetProperty("online", out JsonElement onlineNode)
                              && onlineNode.ValueKind == JsonValueKind.True;
                string? status = ReadString(root, "status");
                DateTimeOffset? statusUntil =
                    root.TryGetProperty("statusUntil", out JsonElement untilNode)
                    && untilNode.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(untilNode.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out DateTimeOffset parsedUntil)
                        ? parsedUntil : null;
                foreach (ChatViewModel chat in Chats)
                {
                    if (!string.Equals(chat.Model.PeerUserId, userId, StringComparison.Ordinal)) continue;
                    chat.Update(chat.Model with
                    {
                        PeerOnline = online,
                        PeerStatus = status ?? string.Empty,
                        PeerStatusUntil = statusUntil
                    });
                    if (SelectedChat?.Model.Id == chat.Model.Id)
                    {
                        PeerPresence = PeerStatusText(chat.Model);
                        ThreadStatus = chat.Model.PeerTyping ? "typing…" : PeerStatusText(chat.Model);
                        NotifyPeerPresenceChanged();
                    }
                }
                return;
            }

            string? eventChatId = ReadString(root, "chatId");
            switch (type)
            {
                case "message.created":
                    if (root.TryGetProperty("message", out JsonElement createdNode))
                    {
                        ChatMessage? created = JsonSerializer.Deserialize<ChatMessage>(
                            createdNode.GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
                        if (created is not null)
                        {
                            PrunePendingDuplicates(new[] { created });
                            if (created.Sender.Id != _user.Id
                                && !created.IsCall)
                            {
                                if (eventChatId == SelectedChat?.Model.Id)
                                {
                                    // Message in the open chat.
                                    SoundService.Play(AppSound.Receive);
                                }
                                else if (!string.IsNullOrWhiteSpace(eventChatId))
                                {
                                    // Message elsewhere. Muted chats still count unread
                                    // badges but stay silent: no sound, no toast.
                                    IncrementUnread(eventChatId);
                                    if (_settings.ShowMessageNotifications && !IsChatMuted(eventChatId))
                                    {
                                        StatusText = SenderName(created) + ": " + Shorten(MessageDisplayText(created), 120);
                                        SoundService.Play(AppSound.Notify);
                                        string toastBody = _settings.HideMessageTextInNotifications
                                            ? "Text"
                                            : Shorten(MessageDisplayText(created), 110);
                                        NotificationService.ShowMessage(
                                            SenderName(created),
                                            string.IsNullOrWhiteSpace(toastBody) ? "New message" : toastBody,
                                            new NotificationAction("Open", () => _ = OpenChatFromNotificationAsync(eventChatId)));
                                    }
                                }
                            }
                        }
                    }
                    QueueRealtimeRefresh(chats: true, messages: eventChatId == SelectedChat?.Model.Id);
                    break;
                case "poll.updated":
                    if (root.TryGetProperty("poll", out JsonElement pollNode)
                        && eventChatId == SelectedChat?.Model.Id)
                    {
                        PollDto? pollState = JsonSerializer.Deserialize<PollDto>(
                            pollNode.GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
                        if (pollState is not null)
                        {
                            foreach (MessageViewModel message in Messages)
                                if (message.HasPoll && message.PollId == pollState.Id)
                                    message.ApplyPollState(pollState);
                        }
                    }
                    QueueRealtimeRefresh(chats: false, messages: false);
                    break;
                case "message.transcript":
                    // Чужая расшифровка/правка голосового — сразу показываем текст.
                    if (root.TryGetProperty("messageId", out JsonElement transcriptIdNode)
                        && root.TryGetProperty("text", out JsonElement transcriptTextNode)
                        && transcriptIdNode.GetString() is { } transcriptMessageId
                        && transcriptTextNode.GetString() is { } transcriptText)
                    {
                        foreach (MessageViewModel transcriptMessage in Messages)
                            if (transcriptMessage.Id == transcriptMessageId)
                                transcriptMessage.SetTranscript(transcriptText, "user");
                    }
                    break;
                case "message.deleted":
                case "message.pinned":
                case "messages.read":
                    QueueRealtimeRefresh(chats: true, messages: eventChatId == SelectedChat?.Model.Id);
                    break;
                case "message.edited":
                    if (root.TryGetProperty("message", out JsonElement editedNode))
                    {
                        ChatMessage? edited = JsonSerializer.Deserialize<ChatMessage>(
                            editedNode.GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
                        if (edited is not null && edited.ChatId == SelectedChat?.Model.Id)
                            UpsertMessage(edited);
                    }
                    QueueRealtimeRefresh(chats: true, messages: false);
                    break;
                case "chat.created":
                case "chat.updated":
                    QueueRealtimeRefresh(chats: true, messages: false);
                    break;
            }
        }
        catch (JsonException) { }
        catch (Exception ex)
        {
            AppLog.Error("Realtime event failed: " + ex.Message);
        }
    }

    private async Task ClearTypingAfterDelayAsync(string chatId)
    {
        await Task.Delay(2500);
        if (SelectedChat?.Model.Id == chatId) TypingText = string.Empty;
    }

    private void IncrementUnread(string? chatId)
    {
        if (string.IsNullOrWhiteSpace(chatId)) return;
        int value = _unreadCounts.TryGetValue(chatId, out int current) ? current : 0;
        _unreadCounts[chatId] = value + 1;
        ChatViewModel? chat = Chats.FirstOrDefault(c => c.Model.Id == chatId);
        chat?.SetUnread(value + 1);
    }

    private void QueueRealtimeRefresh(bool chats, bool messages)
    {
        _realtimeRefreshChats |= chats;
        if (messages)
        {
            _realtimeRefreshMessages = true;
            _realtimeRefreshChatId = SelectedChat?.Model.Id;
        }
        if (_handlingRealtime) return;
        _ = DrainRealtimeRefreshAsync();
    }

    private async Task DrainRealtimeRefreshAsync()
    {
        if (_handlingRealtime) return;
        _handlingRealtime = true;
        try
        {
            while (_realtimeRefreshChats || _realtimeRefreshMessages)
            {
                bool chats = _realtimeRefreshChats;
                bool messages = _realtimeRefreshMessages
                                && _realtimeRefreshChatId is not null
                                && _realtimeRefreshChatId == SelectedChat?.Model.Id;
                _realtimeRefreshChats = false;
                _realtimeRefreshMessages = false;
                _realtimeRefreshChatId = null;
                if (chats) await RefreshChatsAsync(selectFirst: false);
                if (messages) await LoadMessagesAsync(showSpinner: false);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Realtime refresh failed: " + ex.Message);
        }
        finally
        {
            _handlingRealtime = false;
        }
    }

    public void SetRealtimeStatus(RealtimeStatus status, int attempt)
    {
        AppLog.Info($"Realtime: {status} (attempt {attempt})");
        switch (status)
        {
            case RealtimeStatus.Connected:
                ChatsTitle = "Chats";
                ConnectionLabel = "connected";
                IsConnectionOk = true;
                IsConnectionFailed = false;
                if (_realtimeWasDisconnected)
                {
                    _realtimeWasDisconnected = false;
                    _ = OnRealtimeReconnectedAsync();
                }
                break;
            case RealtimeStatus.Reconnecting:
                ChatsTitle = "Chats";
                ConnectionLabel = $"reconnecting… (attempt {attempt})";
                IsConnectionOk = false;
                _realtimeWasDisconnected = true;
                break;
            case RealtimeStatus.Failed:
                ChatsTitle = "Chats";
                ConnectionLabel = "error";
                IsConnectionOk = false;
                IsConnectionFailed = true;
                break;
        }
    }

    private async Task OnRealtimeReconnectedAsync()
    {
        try
        {
            if (_calls is not null) await _calls.OnRealtimeReconnectedAsync();
            if (_realtime is not null) await _realtime.FlushPendingAsync();
        }
        catch
        {
            // Silent rejoin; polling handles failures.
        }
    }

    private void RetryConnection()
    {
        IsConnectionFailed = false;
        ChatsTitle = "Chats · reconnecting";
        _realtime?.Reconnect();
    }

    private async Task HandleCallEventAsync(JsonElement root, string type)
    {
        string? callId = ReadString(root, "callId");
        if (string.IsNullOrEmpty(callId) || _calls is null) return;
        string? chatId = ReadString(root, "chatId");
        string? fromUserId = ReadString(root, "fromUserId");
        // The server sends the caller's display name with the invite; fall back to
        // the local chat list so a call never shows a generic placeholder when we
        // actually know the person.
        string peerName = ReadString(root, "fromName") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(peerName))
        {
            ChatSummary? known = _allChats.FirstOrDefault(c =>
                (!string.IsNullOrWhiteSpace(chatId) && c.Id == chatId)
                || (!string.IsNullOrWhiteSpace(fromUserId) && c.PeerUserId == fromUserId));
            peerName = known?.Title
                       ?? (type == "call.invite" ? "GoPing user" : SelectedChat?.Model.Title ?? "GoPing user");
        }
        switch (type)
        {
            case "call.invite":
                // A muted chat is fully silent: no ring UI, no sound, and the
                // window never raises. The caller just hears ringing until TTL.
                if (IsChatMuted(chatId)
                    || (!string.IsNullOrWhiteSpace(fromUserId)
                        && _allChats.Any(c => c.PeerUserId == fromUserId && c.Muted)))
                {
                    AppLog.Info("Incoming call ignored: chat is muted.");
                    break;
                }
                await _calls.HandleInviteAsync(
                    callId,
                    chatId ?? string.Empty,
                    fromUserId ?? string.Empty,
                    peerName);
                break;
            case "call.accepted":
                await _calls.HandleAcceptedAsync(callId);
                break;
            case "call.rejected":
                await _calls.HandleRejectedAsync(callId);
                break;
            case "call.ended":
                await _calls.HandleEndedAsync(callId, ReadString(root, "reason"));
                break;
            case "call.unavailable":
                _calls.HandleUnavailableAsync(callId);
                break;
            case "call.signal":
                await _calls.HandleSignalAsync(
                    callId,
                    ReadString(root, "kind") ?? string.Empty,
                    root.TryGetProperty("data", out JsonElement data) ? data : default);
                break;
            case "call.peer-rejoined":
                await _calls.HandlePeerRejoinedAsync();
                break;
        }
    }

    // ---------- Calls ----------

    private async Task<bool> EnsureCallEngineAsync()
    {
        if (CallEngineReady) return true;
        if (CallWebViewFactory is null || _calls is null)
        {
            CallStatus = "Call engine is unavailable.";
            return false;
        }
        try
        {
            global::Avalonia.Controls.NativeWebView view = CallWebViewFactory();
            await _calls.InitializeAsync(new AvaloniaCallWebView(view));
            CallEngineReady = true;
            UpdateCallButtonState();
            return true;
        }
        catch (Exception ex)
        {
            CallEngineReady = false;
            CallStatus = "Call engine unavailable: " + ex.Message;
            AppLog.Error("Call engine init failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Универсальная панель-уведомление (в стиле запроса разрешений): заголовок,
    /// текст, иконка и сколько угодно кнопок. Последняя кнопка становится
    /// основной (primary), остальные — secondary. Панель не исчезает сама:
    /// её закрывает кнопка или CloseNotice.
    /// </summary>
    public void ShowNotice(string title, string body, MaterialIconKind icon,
        params (string Label, Action OnClick)[] buttons)
    {
        NoticeTitle = title;
        NoticeBody = body;
        NoticeIcon = icon;
        NoticeButtons.Clear();
        for (int i = 0; i < buttons.Length; i++)
        {
            var (label, onClick) = buttons[i];
            bool primary = i == buttons.Length - 1;
            NoticeButtons.Add(new NoticeButton(label,
                new RelayCommand(_ => { CloseNotice(); onClick(); }), primary, !primary));
        }
        IsNoticeVisible = true;
    }

    public void CloseNotice() => IsNoticeVisible = false;

    /// <summary>Escape в окне нажимает первую кнопку панели (обычно это «отмена»).</summary>
    public void ExecuteFirstNoticeButton()
        => NoticeButtons.FirstOrDefault()?.Command.Execute(null);

    private Task<bool> RequestPermissionAsync(string title, string body)
    {
        _permissionTcs?.TrySetResult(false);
        _permissionTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ShowNotice(title, body, MaterialIconKind.Microphone,
            ("Deny", () => _permissionTcs?.TrySetResult(false)),
            ("Allow", () => _permissionTcs?.TrySetResult(true)));
        return _permissionTcs.Task;
    }

    private async Task<bool> EnsureMicrophonePermissionAsync(string reason)
    {
        if (_settings.MicrophonePermissionGranted) return true;
        bool allowed = await RequestPermissionAsync("Microphone access", reason);
        if (allowed)
        {
            _settings.MicrophonePermissionGranted = true;
            AppSettingsStore.Save(_settings);
        }
        return allowed;
    }

    private void OnCallIncoming(CallInfo call)
    {
        CallPeerName = call.PeerName;
        CallPeerAvatar = null;
        ChatSummary? peerChat = _allChats.FirstOrDefault(c =>
            c.Id == call.ChatId || (!string.IsNullOrWhiteSpace(call.PeerUserId) && c.PeerUserId == call.PeerUserId));
        string? avatar = peerChat is null ? null : DisplayAvatar(peerChat.AvatarDisplayUrl, peerChat.AvatarUrl);
        if (!string.IsNullOrWhiteSpace(avatar)) _ = LoadCallAvatarAsync(null, avatar);
        CallStatus = "Incoming voice call";
        IsIncomingCall = true;
        IsActiveCall = false;
        IsOutgoingCall = false;
        IsCallOverlayVisible = true;
        SoundService.StartRingtone();
        if (_settings.RaiseWindowOnIncomingCall)
        {
            try
            {
                _window.Show();
                _window.WindowState = WindowState.Normal;
                _window.Activate();
            }
            catch { }
        }
        StatusText = "Incoming call from " + call.PeerName;
    }

    private void OnCallStateChanged(global::GoPing.Services.CallStatus status, string text)
    {
        CallStatus = text;
        AppLog.Info($"Call: {status} — {text}");
        switch (status)
        {
            case global::GoPing.Services.CallStatus.Incoming:
                IsCallOverlayVisible = true;
                IsIncomingCall = true;
                IsActiveCall = false;
                IsOutgoingCall = false;
                SoundService.StartRingtone();
                break;
            case global::GoPing.Services.CallStatus.Outgoing:
                IsCallOverlayVisible = true;
                IsIncomingCall = false;
                IsActiveCall = false;
                IsOutgoingCall = true;
                SoundService.StopRingtone();
                break;
            case global::GoPing.Services.CallStatus.Active:
                IsCallOverlayVisible = true;
                IsIncomingCall = false;
                IsActiveCall = true;
                IsOutgoingCall = false;
                SoundService.StopRingtone();
                _callConnectedAt ??= DateTime.UtcNow;
                _callDurationTimer.Start();
                break;
            case global::GoPing.Services.CallStatus.Idle:
            case global::GoPing.Services.CallStatus.Ended:
            case global::GoPing.Services.CallStatus.Busy:
            case global::GoPing.Services.CallStatus.NoAnswer:
                SoundService.StopRingtone();
                _callDurationTimer.Stop();
                _callConnectedAt = null;
                CallDuration = "0:00";
                IsIncomingCall = false;
                IsActiveCall = false;
                IsOutgoingCall = false;
                IsLocalSpeaking = false;
                IsRemoteSpeaking = false;
                IsCallOverlayVisible = false;
                IsShareSettingsVisible = false;
                IsVolumePanelVisible = false;
                CallPeerAvatar = null;
                CallScreenFrame = null;
                OwnScreenFrame = null;
                if (IsCallVideoVisible) SetCallVideoVisible(false);
                CloseScreenPicker();
                if (status == global::GoPing.Services.CallStatus.NoAnswer)
                {
                    // Ошибка и цитата в универсальной панельке: первая строка
                    // текста это заголовок, остальное тело. Панель сама не
                    // исчезает, её закрывает кнопка «Понятно».
                    int noticeSplit = text.IndexOf('\n');
                    ShowNotice(
                        noticeSplit > 0 ? text[..noticeSplit] : text,
                        noticeSplit > 0 ? text[(noticeSplit + 1)..] : string.Empty,
                        MaterialIconKind.PhoneMissed,
                        ("Понятно", () => { }));
                }
                break;
        }
        UpdateSelfPreview();
        UpdateCallButtonState();
    }

    private void UpdateSelfPreview()
    {
        bool show = !IsCallVideoVisible && (IsActiveCall || IsOutgoingCall || IsIncomingCall);
        if (IsSelfPreviewVisible == show) return;
        IsSelfPreviewVisible = show;
        _window.ShowCallSelfPreview(show);
    }

    /// <summary>Receives call WebView channels that the call engine does not consume.</summary>
    public void HandleCallBridgeMessage(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (!string.Equals(ReadString(root, "channel"), "video", StringComparison.Ordinal)) return;
            JsonElement value = root.TryGetProperty("value", out JsonElement found) ? found : default;
            bool active = value.ValueKind == JsonValueKind.True;
            if (IsCallVideoVisible != active) SetCallVideoVisible(active);
        }
        catch (JsonException) { }
    }

    private void SetCallVideoVisible(bool visible)
    {
        IsCallVideoVisible = visible;
        _window.ShowCallVideo(visible);
        UpdateSelfPreview();
    }

    private void OnCallSpeakingChanged(bool local, bool remote)
    {
        IsLocalSpeaking = local;
        IsRemoteSpeaking = remote;
        // CallStatus stays a pure call-state line (Calling/Connecting/…);
        // speaking is shown by the ring indicators only.
    }

    private void OnCallStatsUpdated(CallStatsSnapshot stats)
    {
        string rtt = stats.RttMs is int ms ? ms + " ms" : "—";
        string jitter = stats.JitterMs is double j ? j.ToString("F1", CultureInfo.InvariantCulture) + " ms" : "—";
        string lost = stats.PacketsLost is int lostPackets ? lostPackets.ToString(CultureInfo.InvariantCulture) : "—";
        CallStats = $"RTT {rtt} · Jitter {jitter} · Lost {lost}";
    }

    private void OnCallScreenShareStateChanged(bool active, string? source)
    {
        IsScreenSharing = active;
        if (!active)
        {
            IsShareSettingsVisible = false;
            // When the share stops the last frames must not stay frozen on screen.
            CallScreenFrame = null;
            OwnScreenFrame = null;
            if (!string.IsNullOrEmpty(source)) CallStatus = source;
        }
    }

    private void OnCallPeerMediaStateChanged(bool peerMuted, bool peerDeafened)
    {
        // Peer mic state is reflected by the mic icon, not by CallStatus.
    }

    private void OnCallBusy(string message)
    {
        StatusText = message;
        CallStatus = message;
    }

    private void UpdateCallDuration()
    {
        // The peer may stop sharing without an explicit local event (track ended,
        // signal lost): drop the stale last frame instead of freezing on it.
        if (CallScreenFrame is not null
            && DateTimeOffset.UtcNow - _lastScreenFrameUtc > TimeSpan.FromSeconds(2))
        {
            CallScreenFrame = null;
        }

        if (_callConnectedAt is not DateTime started) return;
        TimeSpan elapsed = DateTime.UtcNow - started;
        CallDuration = $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
    }

    private void UpdateCallButtonState()
    {
        // The engine now starts on the first call, so the button must not depend on it.
        CanStartCall = _calls?.Current is null
                       && SelectedChat is not null
                       && !SelectedChat.Model.IsFavorites
                       && !string.IsNullOrWhiteSpace(SelectedChat.Model.PeerUserId);
        OnPropertyChanged(nameof(CanStartCall));
    }

    private async Task StartCallAsync()
    {
        if (_calls is null || SelectedChat is null) return;
        ChatSummary chat = SelectedChat.Model;
        if (chat.IsFavorites || string.IsNullOrWhiteSpace(chat.PeerUserId)) return;

        bool allowed = await EnsureMicrophonePermissionAsync(
            "GoPing needs access to your microphone to start a voice call. Your audio is sent peer-to-peer.");
        if (!allowed) return;
        if (!await EnsureCallEngineAsync()) return;

        try
        {
            IsCallOverlayVisible = true;
            IsIncomingCall = false;
            IsActiveCall = false;
            IsOutgoingCall = true;
            CallPeerName = chat.Title;
            CallPeerAvatar = SelectedChat.Avatar;
            string? avatar = DisplayAvatar(chat.AvatarDisplayUrl, chat.AvatarUrl);
            if (string.IsNullOrWhiteSpace(avatar)) CallPeerAvatar = null;
            else _ = LoadCallAvatarAsync(chat.Id, avatar);
            CallStatus = "Calling…";
            await _calls.StartOutgoingAsync(chat.Id, chat.PeerUserId, chat.Title);
            UpdateCallButtonState();
        }
        catch (Exception ex)
        {
            CallStatus = ex.Message;
        }
    }

    private async Task AcceptCallAsync()
    {
        if (_calls is null) return;
        bool allowed = await EnsureMicrophonePermissionAsync(
            "GoPing needs access to your microphone to accept this call. Your audio is sent peer-to-peer.");
        if (!allowed) return;
        if (!await EnsureCallEngineAsync()) return;
        try { await _calls.AcceptIncomingAsync(); }
        catch (Exception ex) { CallStatus = ex.Message; }
    }

    private async Task RejectCallAsync()
    {
        if (_calls is null) return;
        try { await _calls.RejectIncomingAsync(); }
        catch (Exception ex) { CallStatus = ex.Message; }
    }

    private async Task EndCallAsync()
    {
        if (_calls is null) return;
        try { await _calls.EndAsync(); }
        catch (Exception ex) { CallStatus = ex.Message; }
    }

    private async Task ToggleMuteAsync()
    {
        if (_calls is null) return;
        IsMuted = !IsMuted;
        try { await _calls.SetMutedAsync(IsMuted); }
        catch (Exception ex) { CallStatus = ex.Message; IsMuted = !IsMuted; }
    }

    private async Task ToggleDeafenAsync()
    {
        if (_calls is null) return;
        IsDeafened = !IsDeafened;
        try { await _calls.SetDeafenedAsync(IsDeafened); }
        catch (Exception ex) { CallStatus = ex.Message; IsDeafened = !IsDeafened; }
    }

    private async Task ToggleScreenShareAsync()
    {
        if (_calls is null) return;
        try
        {
            if (IsScreenSharing)
                await _calls.StopScreenShareAsync();
            else
                OpenScreenPicker();
        }
        catch (Exception ex)
        {
            CallStatus = ex.Message;
        }
    }

    private void OpenScreenPicker()
    {
        Monitors.Clear();
        Windows.Clear();
        SelectedMonitor = null;
        SelectedWindow = null;

        IReadOnlyList<ScreenShareSource> sources = ScreenSourceProvider?.Invoke()
            ?? Array.Empty<ScreenShareSource>();
        foreach (ScreenShareSource source in sources)
        {
            var item = new ScreenShareItem(source);
            if (source.Kind == ScreenShareKind.Monitor) Monitors.Add(item);
            else Windows.Add(item);
            _ = LoadScreenPreviewAsync(item);
        }

        IsScreenPickerVisible = true;
        OnPropertyChanged(nameof(HasScreenSources));
    }

    private void CloseScreenPicker()
    {
        IsScreenPickerVisible = false;
    }

    private async Task ShareSelectedScreenAsync()
    {
        ScreenShareItem? selected = SelectedMonitor ?? SelectedWindow;
        ScreenShareSource? source = selected?.Source;
        if (source is null || _calls is null) return;
        CloseScreenPicker();
        try
        {
            CallStatus = "Starting screen share…";
            await _calls.StartScreenShareAsync(source);
            CallStatus = "Screen sharing";
        }
        catch (Exception ex)
        {
            CallStatus = ex.Message;
        }
    }

    private async Task LoadScreenPreviewAsync(ScreenShareItem item)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            byte[]? jpeg = await Task.Run(() => OperatingSystem.IsWindows()
                ? ScreenCaptureService.CaptureJpeg(item.Source, 320, 60)
                : null);
            if (jpeg is null) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                using var stream = new MemoryStream(jpeg);
                item.Thumbnail = new Bitmap(stream);
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Screen preview failed for " + item.Name + ": " + ex.Message);
        }
    }

    private async Task ApplyPeerCallVolumeAsync()
    {
        OnPropertyChanged(nameof(PeerCallVolumeText));
        if (_calls is null) return;
        try { await _calls.SetRemoteVolumeAsync(_peerCallVolume); }
        catch (Exception ex) { CallStatus = ex.Message; }
    }

    /// <summary>"Refresh" in the share popup: restart the share for the same
    /// source so the new FPS / resolution / bitrate settings take effect.
    /// The restart is silent for viewers (no ss-stop): a fresh ss-offer
    /// re-anchors them and their picture keeps playing.</summary>
    private async Task RestartShareWithSettingsAsync()
    {
        IsShareSettingsVisible = false;
        if (!IsScreenSharing || _calls is null) return;
        try
        {
            CallStatus = "Updating screen share…";
            await _calls.RestartScreenShareAsync();
            CallStatus = "Screen sharing";
        }
        catch (Exception ex)
        {
            CallStatus = ex.Message;
        }
    }

    // ---------- My avatar ----------

    private async Task LoadMyAvatarAsync(bool refresh = false)
    {
        string? url = DisplayAvatar(_user.AvatarDisplayUrl, _user.AvatarUrl);
        MyAvatarInitial = InitialFor(string.IsNullOrWhiteSpace(_user.Nickname) ? _user.Username : _user.Nickname);
        if (string.IsNullOrWhiteSpace(url))
        {
            if (refresh) MyAvatarBitmap = null;
            return;
        }
        try
        {
            string loadUrl = ResolveMediaUrl(url);
            if (refresh)
                loadUrl += (loadUrl.Contains('?') ? "&" : "?") + "v=" + DateTime.UtcNow.Ticks;
            Bitmap? bitmap = await _images.LoadAsync(loadUrl, 80);
            if (string.Equals(DisplayAvatar(_user.AvatarDisplayUrl, _user.AvatarUrl), url, StringComparison.Ordinal))
                MyAvatarBitmap = bitmap;
        }
        catch
        {
            // Keep the existing avatar if a refresh fails.
        }
    }

    private async Task UploadAvatarAsync()
    {
        string? path = await _window.PickFileAsync(audioOnly: false);
        if (path is null) return;
        StatusText = "Uploading avatar…";
        if (IsProfileOpen) ProfileStatus = "Uploading avatar…";
        try
        {
            UserProfile updated = await _api.UploadAvatarAsync(path);
            _user = updated;
            OnPropertyChanged(nameof(User));
            OnPropertyChanged(nameof(HasUploadedAvatar));
            await LoadMyAvatarAsync(refresh: true);
            ProfileNickname = _user.Nickname ?? ProfileNickname;
            ProfileUsername = _user.Username ?? ProfileUsername;
            ProfileBio = _user.Bio ?? ProfileBio;
            StatusText = "Avatar updated.";
            if (IsProfileOpen) ProfileStatus = "Avatar updated.";
        }
        catch (Exception ex)
        {
            StatusText = "Avatar upload failed: " + ex.Message;
            if (IsProfileOpen) ProfileStatus = ex.Message;
            AppLog.Error("Avatar upload failed: " + ex.Message);
        }
    }

    // ---------- Settings and maintenance ----------

    private void ToggleTheme() => DarkTheme = !DarkTheme;

    private void TogglePeerPanel()
    {
        if (IsPeerPanelVisible)
        {
            ClosePeerPanel();
            return;
        }

        IsPeerPanelVisible = true;
        _window?.AnimatePeerPanel(true);
    }

    private void ClosePeerPanel()
    {
        if (!IsPeerPanelVisible) return;
        IsPeerPanelVisible = false;
        _window?.AnimatePeerPanel(false);
    }

    // ---------- Own profile (same layout as the original WPF client) ----------

    private void OpenProfile()
    {
        IsProfileCardOpen = false;
        ClosePeerPanel();
        IsSettingsOpen = false;
        IsConsoleOpen = false;
        ProfileNickname = _user.Nickname ?? string.Empty;
        ProfileUsername = _user.Username ?? string.Empty;
        ProfileBio = _user.Bio ?? string.Empty;
        ProfileStatus = string.Empty;
        IsProfileOpen = true;
    }

    private void CloseProfile() => IsProfileOpen = false;

    /// <summary>Presence dot near the peer avatar in the chat header / profile panel.</summary>
    public bool HasPeerPresenceDot => SelectedChat is { } chat && chat.Model.PeerOnline;

    public IBrush PeerPresenceBrush => SelectedChat?.Model.PeerStatus switch
    {
        "idle" => StatusIdleBrush,
        "dnd" => StatusDndBrush,
        _ => StatusOnlineBrush,
    };

    /// <summary>Status line inside the peer profile panel: colored dot + capitalized label.</summary>
    public string PeerStatusLabel
    {
        get
        {
            ChatSummary? chat = SelectedChat?.Model;
            if (chat is null || chat.IsFavorites) return string.Empty;
            return chat.PeerTyping ? "typing…" : PeerStatusText(chat);
        }
    }

    private void NotifyPeerPresenceChanged()
    {
        OnPropertyChanged(nameof(HasPeerPresenceDot));
        OnPropertyChanged(nameof(PeerPresenceBrush));
        OnPropertyChanged(nameof(PeerStatusLabel));
    }

    /// <summary>
    /// Re-renders every presence text against the current time (statuses and
    /// "Last seen …" lines age in place instead of freezing at render time).
    /// </summary>
    private void RefreshPresenceTexts()
    {
        foreach (ChatViewModel chat in Chats)
            chat.RaisePresenceAged();

        RefreshHeroBackground();

        if (SelectedChat is { } selected && !selected.IsFavorites)
        {
            ThreadStatus = selected.Model.PeerTyping ? "typing…" : PeerStatusText(selected.Model);
            PeerPresence = ThreadStatus;
            NotifyPeerPresenceChanged();
        }
    }

    /// <summary>
    /// Re-reads the chat list so my own status change (e.g. Invisible) instantly
    /// re-renders every peer the way the server now filters presence for me.
    /// </summary>
    private async Task RefreshPresenceViewsAsync()
    {
        try
        {
            await RefreshChatsAsync(selectFirst: false, selectChatId: SelectedChat?.Model.Id);
            if (SelectedChat is { } chat)
            {
                PeerPresence = chat.Model.PeerTyping ? "typing…" : PeerStatusText(chat.Model);
                ThreadStatus = chat.Model.PeerTyping ? "typing…" : PeerStatusText(chat.Model);
                NotifyPeerPresenceChanged();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Presence refresh failed: " + ex.Message);
        }
    }

    /// <summary>Applies a status chosen in the profile card. Parameter: "status" or "status:minutes"
    /// (0 minutes = until I turn it back on).</summary>
    private void SetStatus(object? parameter)
    {
        string raw = parameter as string ?? "online";
        int separator = raw.IndexOf(':');
        string status = separator < 0 ? raw : raw[..separator];
        string minutesPart = separator < 0 ? string.Empty : raw[(separator + 1)..];
        int? minutes = int.TryParse(minutesPart, out int parsed) && parsed > 0 ? parsed : null;
        _ = ApplyStatusAsync(status, minutes);
    }

    private async Task ApplyStatusAsync(string status, int? minutes)
    {
        IsStatusMenuOpen = false;
        CollapseStatusSections();
        try
        {
            await _api.SetStatusAsync(status, minutes);
        }
        catch (Exception ex)
        {
            AppLog.Error("Set status failed: " + ex.Message);
        }

        // Сервер держит статус и снимет его сам; здесь просто отражаем выбор сразу.
        DateTimeOffset? until = minutes is int m ? DateTimeOffset.Now.AddMinutes(m) : null;
        _user = _user with { Status = status, StatusUntil = until };
        OnPropertyChanged(nameof(User));
        OnPropertyChanged(nameof(MyStatus));
        OnPropertyChanged(nameof(MyStatusLabel));
        OnPropertyChanged(nameof(MyStatusBrush));
        // Свой клиент не получает собственное presence-событие — перечитываем список,
        // чтобы скрытие/возврат чужих статусов применились мгновенно.
        _ = RefreshPresenceViewsAsync();
    }

    /// <summary>Copies my user id to the clipboard from the profile card.</summary>
    private async Task CopyMyIdAsync()
    {
        IsProfileCardOpen = false;
        try
        {
            TopLevel? top = _window is not null ? TopLevel.GetTopLevel(_window) : null;
            if (top?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(_user.Id);
        }
        catch (Exception ex)
        {
            AppLog.Error("Copy ID failed: " + ex.Message);
        }
    }

    private async Task SaveProfileAsync()
    {
        if (ProfileBusy) return;
        string nickname = ProfileNickname.Trim();
        string username = ProfileUsername.Trim();
        string bio = ProfileBio.Trim();

        if (nickname.Length == 0)
        {
            ProfileStatus = "Enter a nickname.";
            return;
        }
        if (username.Length < 3)
        {
            ProfileStatus = "Username must be at least 3 characters.";
            return;
        }

        ProfileBusy = true;
        ProfileStatus = "Saving…";
        try
        {
            UserProfile updated = await _api.UpdateProfileAsync(nickname, username, bio);
            _user = updated;
            OnPropertyChanged(nameof(User));
            OnPropertyChanged(nameof(HasMyBio));
            OnPropertyChanged(nameof(HasUploadedAvatar));
            await LoadMyAvatarAsync();
            ProfileStatus = "Saved.";
            MyAvatarInitial = InitialFor(string.IsNullOrWhiteSpace(_user.Nickname) ? _user.Username : _user.Nickname);
            IsProfileOpen = false;
        }
        catch (Exception ex)
        {
            ProfileStatus = ex.Message;
            AppLog.Error("Profile update failed: " + ex.Message);
        }
        finally
        {
            ProfileBusy = false;
        }
    }

    private async Task RemoveAvatarAsync()
    {
        if (ProfileBusy) return;
        ProfileBusy = true;
        ProfileStatus = "Removing avatar…";
        try
        {
            UserProfile updated = await _api.DeleteAvatarAsync();
            _user = updated;
            OnPropertyChanged(nameof(User));
            OnPropertyChanged(nameof(HasUploadedAvatar));
            // Deletion clears the uploaded file; reload the server-generated avatar right away.
            await LoadMyAvatarAsync(refresh: true);
            ProfileStatus = "Avatar removed.";
        }
        catch (Exception ex)
        {
            ProfileStatus = ex.Message;
            AppLog.Error("Avatar removal failed: " + ex.Message);
        }
        finally
        {
            ProfileBusy = false;
        }
    }

    private void ApplyLimits(LimitsConfig limits)
    {
        _settings.ApplyLimits(limits);
    }

    private async Task LoadLimitsFromServerAsync()
    {
        // Limits are enforced silently; the old Settings editor was removed.
        try { ApplyLimits(await _api.GetLimitsAsync()); }
        catch { /* local limits stay in effect */ }
    }

    private void ApplyActiveServer()
    {
        ServerEntry? active = _settings.ActiveServer;
        if (active is null || string.IsNullOrWhiteSpace(active.Url)) return;
        try
        {
            _api.SetBaseUrl(active.Url.Trim());
            _realtime?.Reconnect();
            AppLog.Info("Using server " + active.Name + " at " + active.Url);
        }
        catch (Exception ex)
        {
            AppLog.Error("Server address was rejected: " + ex.Message);
        }
    }

    private void UpdateCacheSizeText()
    {
        // Called from a background task: both estimates enumerate whole folders.
        long systemBytes = CacheService.EstimateSize();
        (long mediaBytes, int mediaFiles) = MediaImageService.EstimateMediaCache();
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            string FormatMb(long bytes) => $"{bytes / (1024.0 * 1024.0):F1} MB";
            CacheSizeText = systemBytes > 0 ? FormatMb(systemBytes) : "empty";
            MediaCacheSizeText = mediaFiles > 0
                ? $"{mediaFiles} file{((mediaFiles == 1) ? string.Empty : "s")}, {FormatMb(mediaBytes)}"
                : "empty";
            long total = systemBytes + mediaBytes;
            TotalCacheSizeText = total > 0 ? FormatMb(total) : "empty";
            ClearAllCacheButtonText = total > 0 ? $"Clear everything  ·  {FormatMb(total)}" : "Clear everything";

            // Telegram-style donut: shares of the total on-disk usage.
            double systemShare = total > 0 ? systemBytes / (double)total : 0;
            double mediaShare = total > 0 ? mediaBytes / (double)total : 0;
            SystemCachePercentText = total > 0 ? $"{systemShare * 100.0:F0}%" : "0%";
            MediaCachePercentText = total > 0 ? $"{mediaShare * 100.0:F0}%" : "0%";
            var segments = new List<GoPing.Controls.DonutSegment>();
            if (systemBytes > 0)
                segments.Add(new GoPing.Controls.DonutSegment { Value = systemBytes, Brush = new SolidColorBrush(Color.FromRgb(0x5B, 0x8D, 0xEF)) });
            if (mediaBytes > 0)
                segments.Add(new GoPing.Controls.DonutSegment { Value = mediaBytes, Brush = new SolidColorBrush(Color.FromRgb(0xF0, 0xB2, 0x32)) });
            CacheDonutSegments = segments;
        });
    }

    private void ClearCache()
    {
        long before = CacheService.EstimateSize();
        CacheService.Clear();
        CacheSizeText = before > 0
            ? $"About {before / (1024.0 * 1024.0):F1} MB will be removed on restart."
            : "Cache is already empty.";
        AppLog.Info("Cache cleanup scheduled.");
        _ = Task.Run(UpdateCacheSizeText);
    }

    // ---------- Chat context menu ----------

    /// <summary>True when the chat is muted for this account (server-side flag).</summary>
    public bool IsChatMuted(string? chatId)
        => !string.IsNullOrWhiteSpace(chatId) && _allChats.Any(c => c.Id == chatId && c.Muted);

    private async Task ToggleChatPinAsync(ChatViewModel? chat)
    {
        // Favorites can be pinned too: it is a regular chat in the list now.
        if (chat is null || _api is null) return;
        bool pinned = !chat.Model.Pinned;
        try
        {
            await _api.SetChatPinnedAsync(chat.Model.Id, pinned);
            chat.Update(chat.Model with { Pinned = pinned });
            StatusText = pinned ? "Chat pinned." : "Chat unpinned.";
            AppLog.Info("Chat " + chat.Model.Id + (pinned ? " pinned." : " unpinned."));
            _ = RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText = "Could not update pin: " + ex.Message;
        }
    }

    /// <summary>Mutes or unmutes a chat. minutes = null mutes until turned back.</summary>
    public async Task MuteChatAsync(ChatViewModel? chat, bool mute, int? minutes)
    {
        if (chat is null || _api is null) return;
        try
        {
            await _api.SetChatMutedAsync(chat.Model.Id, mute, minutes);
            chat.Update(chat.Model with { Muted = mute, MutedUntil = mute && minutes != null ? DateTimeOffset.Now.AddMinutes(minutes.Value) : null });
            StatusText = mute
                ? minutes is null
                    ? "Muted: no notifications or calls from this chat until you turn it back."
                    : $"Muted for {minutes} min: no notifications or calls."
                : "Notifications and calls are back on.";
            AppLog.Info("Chat " + chat.Model.Id + (mute ? " muted" : " unmuted")
                        + (mute && minutes != null ? " for " + minutes + " min." : "."));
            _ = RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText = "Could not update mute: " + ex.Message;
        }
    }

    private void ConfirmDeleteChat(ChatViewModel? chat)
    {
        if (chat is null || chat.IsFavorites) return;
        ShowNotice(
            "Delete chat?",
            "The chat with " + chat.Title + " will be deleted for both of you, along with its history. This cannot be undone.",
            MaterialIconKind.DeleteOutline,
            ("Delete", () => _ = DeleteChatConfirmedAsync(chat)),
            ("Cancel", () => { }));
    }

    private async Task DeleteChatConfirmedAsync(ChatViewModel? chat)
    {
        if (chat is null || _api is null) return;
        try
        {
            await _api.DeleteChatAsync(chat.Model.Id);
            StatusText = "Chat deleted.";
            AppLog.Info("Chat " + chat.Model.Id + " deleted.");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText = "Could not delete chat: " + ex.Message;
        }
    }

    private async Task CopyChatIdAsync(ChatViewModel? chat)
    {
        string id = chat?.Model.PeerUserId ?? chat?.Model.Id ?? string.Empty;
        if (string.IsNullOrWhiteSpace(id)) return;
        try
        {
            TopLevel? top = _window is not null ? TopLevel.GetTopLevel(_window) : null;
            if (top?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(id);
            StatusText = "ID copied.";
        }
        catch (Exception ex)
        {
            AppLog.Error("Copy chat ID failed: " + ex.Message);
        }
    }

    private async Task StartCallForChatAsync(ChatViewModel? chat)
    {
        if (chat is null || chat.IsFavorites) return;
        SelectedChat = chat;
        await StartCallAsync();
    }

    // ---------- Console helpers ----------

    private async Task CopyConsoleAsync()
    {
        string text = string.Join(Environment.NewLine, ConsoleLines);
        if (text.Length == 0)
        {
            StatusText = "Console is empty.";
            return;
        }
        await _window.CopyToClipboardAsync(text);
        StatusText = "Console copied to clipboard.";
    }

    private void CopyConsole() => _ = CopyConsoleAsync();

    private void OpenLogFile()
    {
        string? path = AppLog.FilePath;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                StatusText = "Log file does not exist yet.";
                return;
            }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText = "Could not open log file: " + ex.Message;
            AppLog.Error("Open log file failed: " + ex.Message);
        }
    }

    // ---------- Updates (restored from the original WPF desktop client) ----------

    private void OpenSettings()
    {
        IsProfileCardOpen = false;
        ApplyUpdateSettingsToUi();
        IsSettingsOpen = true;
    }

    private void ApplyUpdateSettingsToUi()
    {
        UpdateVersionText = $"Current version: {UpdateService.CurrentVersion}";
        if (_pendingUpdate is not null) ShowUpdateInfo(_pendingUpdate);
    }

    private void ShowCompletionNotice()
    {
        UpdateCompletionNotice? notice = UpdateService.ConsumeCompletionNotice();
        if (notice is null) return;
        AppLog.Info("Update " + notice.Version + " applied successfully.");
        NotificationService.ShowUpdateApplied(notice);
        OpenSettings();
        UpdateStatusText =
            $"GoPing was successfully updated to {notice.Version}. Release notes are shown below.";
        HasUpdateNotes = true;
        UpdateNotesText = string.IsNullOrWhiteSpace(notice.Notes)
            ? $"GoPing {notice.Version} installed."
            : notice.Notes;
    }

    private static bool DownloadedFileReady()
        => UpdateService.DownloadedPath is { } path && File.Exists(path);

    private void ShowUpdateInfo(UpdateInfo info)
    {
        IsUpdateAvailable = true;
        UpdateAvailableTooltip = $"Update {info.Version} available — open Settings";
        IsUpdateInstallVisible = true;

        string notes = string.IsNullOrWhiteSpace(info.Notes) ? string.Empty : info.Notes.Trim();
        if (notes.Length > 16000) notes = notes[..16000] + "\n… (release notes truncated)";
        if (notes.Length > 0)
        {
            HasUpdateNotes = true;
            UpdateNotesText = $"{info.ReleaseName}{(info.IsPrerelease ? " (BETA)" : "")}\n\n{notes}";
        }
        else
        {
            HasUpdateNotes = false;
            UpdateNotesText = string.Empty;
        }

        string beta = info.IsPrerelease ? " (beta)" : "";
        string size = info.AssetSize > 0
            ? $", {info.AssetSize / (1024.0 * 1024.0):F1} MB"
            : "";
        if (DownloadedFileReady())
        {
            InstallButtonText = "Install update";
            UpdateStatusText =
                $"Version {info.Version}{beta}{size} downloaded. Click Install update to apply and restart.";
        }
        else
        {
            InstallButtonText = "Download & install";
            UpdateStatusText =
                $"Version {info.Version}{beta}{size} is available. Downloading automatically…";
        }
    }

    private async Task CheckForUpdatesSilentAsync()
    {
        try
        {
            UpdateInfo? info = await UpdateService.CheckAsync(
                UpdateService.NormalizeRepo(_settings.UpdateGitHubRepo), _settings.UseBetaUpdates);
            if (info is null) return;
            _pendingUpdate = info;
            ShowUpdateInfo(info);
            AppLog.Info($"Update {info.Version} available{(info.IsPrerelease ? " (beta)" : "")} — downloading.");
            await AutoDownloadAsync(info, showProgress: false);
        }
        catch (Exception ex)
        {
            AppLog.Debug("Startup update check skipped: " + ex.Message);
        }
    }

    private async Task AutoDownloadAsync(UpdateInfo info, bool showProgress)
    {
        if (DownloadedFileReady()) return;
        try
        {
            if (showProgress)
            {
                IsUpdateProgressVisible = true;
                UpdateProgress = 0;
            }
            var progress = showProgress
                ? new Progress<double>(p => Dispatcher.UIThread.Post(() => UpdateProgress = p))
                : null;
            string file = await UpdateService.DownloadAsync(info, progress);
            if (!await UpdateService.VerifyAsync(file, info))
            {
                UpdateStatusText = "Checksum mismatch — automatic download aborted.";
                AppLog.Error("Update checksum mismatch for " + info.AssetName);
                return;
            }
            UpdateService.RememberDownload(file);
            InstallButtonText = "Install update";
            UpdateStatusText =
                $"Version {info.Version} downloaded. Click Install update to apply and restart.";
            AppLog.Info("Update downloaded: " + file);
            NotificationService.ShowUpdateReady(info, new NotificationAction("Install now", () =>
                Dispatcher.UIThread.Post(() => _ = UpdateInstallButtonAsync())));
        }
        catch (Exception ex)
        {
            AppLog.Error("Auto-download failed: " + ex.Message);
            UpdateStatusText = "Auto-download failed — click Download & install to retry.";
        }
        finally
        {
            if (showProgress) IsUpdateProgressVisible = false;
        }
    }

    private async Task RunUpdateCheckAsync()
    {
        if (!IsUpdateSupported || _updateBusy) return;
        _updateBusy = true;
        UpdateBusy = true;
        UpdateStatusText = "Checking for updates…";
        try
        {
            UpdateInfo? info = await UpdateService.CheckAsync(
                UpdateService.NormalizeRepo(_settings.UpdateGitHubRepo), _settings.UseBetaUpdates);
            if (info is null)
            {
                _pendingUpdate = null;
                UpdateService.ClearDownloaded();
                IsUpdateAvailable = false;
                IsUpdateInstallVisible = false;
                HasUpdateNotes = false;
                UpdateNotesText = string.Empty;
                UpdateStatusText = $"You're up to date (v{UpdateService.CurrentVersion}).";
                AppLog.Info("No update available.");
                return;
            }
            if (_pendingUpdate?.Version != info.Version) UpdateService.ClearDownloaded();
            _pendingUpdate = info;
            ShowUpdateInfo(info);
            AppLog.Info($"Update {info.Version} found{(info.IsPrerelease ? " (beta)" : "")}.");
            await AutoDownloadAsync(info, showProgress: true);
        }
        catch (Exception ex)
        {
            UpdateStatusText = $"Update check failed: {ex.Message}";
            AppLog.Error("Update check failed: " + ex.Message);
        }
        finally
        {
            _updateBusy = false;
            UpdateBusy = false;
        }
    }

    private async Task UpdateInstallButtonAsync()
    {
        if (!IsUpdateSupported || _updateBusy) return;
        _updateBusy = true;
        UpdateBusy = true;
        IsUpdateProgressVisible = true;
        UpdateProgress = 0;
        try
        {
            UpdateInfo? info = _pendingUpdate ?? await UpdateService.CheckAsync(
                UpdateService.NormalizeRepo(_settings.UpdateGitHubRepo), _settings.UseBetaUpdates);
            if (info is null)
            {
                UpdateStatusText = $"You're up to date (v{UpdateService.CurrentVersion}).";
                return;
            }

            string file = DownloadedFileReady()
                ? UpdateService.DownloadedPath!
                : await UpdateService.DownloadAsync(
                    info, new Progress<double>(p => Dispatcher.UIThread.Post(() => UpdateProgress = p)));

            UpdateStatusText = "Verifying download…";
            if (!await UpdateService.VerifyAsync(file, info))
            {
                UpdateStatusText = "Checksum mismatch — update aborted. Try again later.";
                return;
            }

            UpdateStatusText = "Installing… GoPing will restart in a moment.";
            AppLog.Info("Installing update " + info.Version + " (" + (info.IsInstaller ? "installer" : "zip") + ")…");
            UpdateService.ApplyAndRestart(info, file);
            await Task.Delay(600);
            global::GoPing.App.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateStatusText = $"Update failed: {ex.Message}";
            AppLog.Error("Update failed: " + ex.Message);
        }
        finally
        {
            _updateBusy = false;
            UpdateBusy = false;
            IsUpdateProgressVisible = false;
        }
    }

    private async Task SignOutAsync()
    {
        IsProfileCardOpen = false;
        try { await _api.LogoutAsync(); }
        catch { /* local sign-out still succeeds */ }
        SessionStore.Clear();
        StopRealtime();
        (global::GoPing.App.Current as global::GoPing.App)?.OpenLogin();
        Close();
    }

    // ---------- Emoji catalog (Unicode text only) ----------

    private void InitializeEmojis()
    {
        foreach (UnicodeEmojiCategory category in UnicodeEmojiCatalog.Categories)
            EmojiCategories.Add(new EmojiCategoryChip(this, category.Name));
        if (EmojiCategories.Count > 0)
            _selectedEmojiCategory = EmojiCategories[0].Name;
        RefreshEmojis();
    }

    private void RefreshEmojis()
    {
        Emojis.Clear();
        string query = EmojiSearch.Trim();
        UnicodeEmojiCategory? category = UnicodeEmojiCatalog.Categories
            .FirstOrDefault(c => c.Name == SelectedEmojiCategory);
        IEnumerable<UnicodeEmoji> source = query.Length > 0
            ? UnicodeEmojiCatalog.Categories.SelectMany(c => c.Items)
              .Where(e => e.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            : category?.Items ?? UnicodeEmojiCatalog.Categories.SelectMany(c => c.Items);
        foreach (UnicodeEmoji emoji in source.Take(160))
            Emojis.Add(new EmojiItem(this, emoji.Char, emoji.Name));
        foreach (EmojiCategoryChip chip in EmojiCategories)
            chip.IsSelected = chip.Name == SelectedEmojiCategory;
        OnPropertyChanged(nameof(SelectedEmojiCategory));
    }

    private void SelectEmoji(string emoji)
    {
        IsEmojiOpen = false;
        // Insert at the caret instead of appending: the picker may be opened
        // with the cursor in the middle of the draft.
        _window.InsertIntoComposer(emoji);
    }

    // ---------- Helpers ----------

    private void OnAppLogAdded(AppLog.Entry entry)
    {
        if (ConsoleLines.Count >= 600) ConsoleLines.RemoveAt(0);
        ConsoleLines.Add(entry.Line);
    }

    internal string ResolveMediaUrlForMessage(string url) => ResolveMediaUrl(url);

    private string ResolveMediaUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        string value = url.Trim();
        if (value.StartsWith("//", StringComparison.Ordinal)) value = "https:" + value;

        Uri baseUri = new(_api.BaseUrl);
        if (Uri.TryCreate(value, UriKind.Absolute, out Uri? absolute))
        {
            if (absolute.IsFile) return absolute.ToString();
            if (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps)
            {
                // Server-generated /media URLs may contain a container-private host.
                if (absolute.AbsolutePath.StartsWith("/media/", StringComparison.OrdinalIgnoreCase))
                {
                    var builder = new UriBuilder(absolute)
                    {
                        Scheme = baseUri.Scheme,
                        Host = baseUri.Host,
                        Port = baseUri.Port
                    };
                    return builder.Uri.ToString();
                }
                return absolute.ToString();
            }
        }

        return baseUri.GetLeftPart(UriPartial.Authority)
            + (value.StartsWith('/') ? value : "/" + value);
    }

    // ---------- Mentions and link previews ----------

    [GeneratedRegex(@"(?<url>https?://[^\s<>""']+)|(?<bareurl>(?<=^|\s)www\.[^\s<>""']+)|(?<mention>(?<=^|\s)@[A-Za-z0-9_]{2,32})")]
    private static partial Regex LinkOrMentionRegex();

    internal static IReadOnlyList<MessageSegment> BuildTextSegments(string? text)
    {
        List<MessageSegment> segments = new();
        if (string.IsNullOrEmpty(text)) return segments;
        int last = 0;
        foreach (Match match in LinkOrMentionRegex().Matches(text))
        {
            if (match.Index > last)
                segments.Add(new MessageSegment("plain", text[last..match.Index], string.Empty));
            if (match.Groups["url"].Success || match.Groups["bareurl"].Success)
                segments.Add(new MessageSegment("link", match.Value, match.Value));
            else
                segments.Add(new MessageSegment("mention", match.Value, match.Value[1..]));
            last = match.Index + match.Length;
        }
        if (last < text.Length)
            segments.Add(new MessageSegment("plain", text[last..], string.Empty));
        return segments;
    }

    private static string? FirstLink(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (Match match in LinkOrMentionRegex().Matches(text))
        {
            if (match.Groups["url"].Success || match.Groups["bareurl"].Success)
                return NormalizeLinkUrl(match.Value);
        }
        return null;
    }

    /// <summary>Scheme-less links (www.example.com/…) get https:// so they can be
    /// fetched for previews and opened in a browser.</summary>
    private static string NormalizeLinkUrl(string url) =>
        url.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + url : url;

    private void OpenExternalLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        url = NormalizeLinkUrl(url);
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText = "Could not open link: " + ex.Message;
        }
    }

    private async Task OpenMentionProfileAsync(string? username)
    {
        if (string.IsNullOrWhiteSpace(username)) return;
        try
        {
            ChatSummary? chat = _allChats.FirstOrDefault(c =>
                string.Equals(c.Username, username, StringComparison.OrdinalIgnoreCase));
            if (chat is null)
            {
                chat = await _api.CreateChatAsync(username);
                await RefreshChatsAsync(selectFirst: false);
                chat = _allChats.FirstOrDefault(c =>
                    string.Equals(c.Username, username, StringComparison.OrdinalIgnoreCase));
            }
            if (chat is null) return;
            ChatViewModel? viewModel = FindChatViewModel(chat.Id);
            if (viewModel is null) return;
            SelectedChat = viewModel;
            await LoadMessagesAsync(chat.Id);
            if (!IsPeerPanelVisible) TogglePeerPanel();
        }
        catch (Exception ex)
        {
            StatusText = "Profile @\"" + username + "\": " + ex.Message;
        }
    }

    private static readonly HttpClient LinkPreviewClient = CreateLinkPreviewClient(useProxy: false);
    private static readonly HttpClient LinkPreviewProxyClient = CreateLinkPreviewClient(useProxy: true);
    private static bool? _localProxyAvailable;
    private readonly ConcurrentDictionary<string, Task<LinkPreviewInfo?>> _linkPreviewTasks = new();

    private static HttpClient CreateLinkPreviewClient(bool useProxy)
    {
        SocketsHttpHandler handler = new() { AutomaticDecompression = DecompressionMethods.All };
        if (useProxy)
        {
            // Common local proxy port (v2rayN/clash HTTP inbound); only used when
            // a direct fetch fails and that port is actually listening.
            handler.Proxy = new WebProxy("http://127.0.0.1:10809");
            handler.ConnectTimeout = TimeSpan.FromSeconds(5);
        }
        HttpClient client = new(handler)
        {
            Timeout = TimeSpan.FromSeconds(6),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GoPingMessenger/1.2 (+link-preview)");
        return client;
    }

    /// <summary>True once a local HTTP proxy on 127.0.0.1:10809 answered; cached.</summary>
    private static bool IsLocalProxyAvailable()
    {
        if (_localProxyAvailable.HasValue) return _localProxyAvailable.Value;
        bool available = false;
        try
        {
            using var probe = new System.Net.Sockets.TcpClient();
            Task connect = probe.ConnectAsync("127.0.0.1", 10809);
            if (connect.Wait(TimeSpan.FromMilliseconds(300)) && probe.Connected) available = true;
            probe.Close();
        }
        catch
        {
            available = false;
        }
        _localProxyAvailable = available;
        return available;
    }

    internal void RequestLinkPreview(MessageViewModel target)
    {
        if (!target.ShowText || target.HasLinkPreview || target.LinkPreviewLoading) return;
        string? url = FirstLink(target.Model.Text);
        if (url is null) return;
        target.LinkPreviewLoading = true;
        _ = LoadLinkPreviewAsync(target, url);
    }

    private async Task LoadLinkPreviewAsync(MessageViewModel target, string url)
    {
        try
        {
            // One fetch per URL, shared by all message view models that re-render.
            Task<LinkPreviewInfo?> task = _linkPreviewTasks.GetOrAdd(
                url, static u => Task.Run(() => FetchLinkPreviewAsync(u)));
            LinkPreviewInfo? info = await task;
            // The text may hold the scheme-less form (www.example.com/…) while the
            // fetch used the normalized https:// URL, so accept either spelling.
            string raw = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url[8..] : url;
            if (info is not null && (target.Model.Text.Contains(url, StringComparison.Ordinal)
                || target.Model.Text.Contains(raw, StringComparison.Ordinal)))
                target.SetLinkPreview(info);
        }
        catch
        {
            // A preview is best-effort: never surface fetch failures to the user.
        }
    }

    private static async Task<LinkPreviewInfo?> FetchLinkPreviewAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return null;

        // YouTube serves an empty shell page to non-browser clients (no
        // videoDetails, "<title> - YouTube"), so metadata comes from the oEmbed
        // API instead, which also confirms the video actually exists.
        if (YouTubeVideoId(url) is string videoId)
        {
            LinkPreviewInfo? oembed = await TryYouTubeOEmbed(url, videoId);
            if (oembed is not null) return oembed;
        }

        string html = string.Empty;
        try
        {
            html = await FetchHtmlAsync(LinkPreviewClient, uri);
        }
        catch
        {
            // Direct internet is commonly unreachable (local VPN proxy setups).
        }

        if (!TryExtractPreviewTitle(html, out string title))
        {
            // Direct fetch failed or returned a page without metadata (consent
            // walls, bot blocking) — retry once through the local HTTP proxy.
            if (!IsLocalProxyAvailable()) return null;
            try
            {
                html = await FetchHtmlAsync(LinkPreviewProxyClient, uri);
            }
            catch
            {
                return null;
            }
            if (!TryExtractPreviewTitle(html, out title)) return null;
        }

        string host = uri.Host.StartsWith("www.", StringComparison.Ordinal) ? uri.Host[4..] : uri.Host;
        string? thumbnail = ExtractHtmlMeta(html, "og:image");
        return new LinkPreviewInfo(url, host, title, thumbnail);
    }

    /// <summary>Fetches title/thumbnail for a YouTube video through the oEmbed API;
    /// returns null when the video is unavailable (oEmbed answers 404).</summary>
    private static async Task<LinkPreviewInfo?> TryYouTubeOEmbed(string url, string videoId)
    {
        string oembedUrl = "https://www.youtube.com/oembed?url=" +
            Uri.EscapeDataString("https://www.youtube.com/watch?v=" + videoId) + "&format=json";
        foreach (HttpClient client in new[] { LinkPreviewClient, LinkPreviewProxyClient })
        {
            try
            {
                using CancellationTokenSource cts = new(TimeSpan.FromSeconds(6));
                using HttpResponseMessage response = await client.GetAsync(oembedUrl, cts.Token);
                if (!response.IsSuccessStatusCode) continue;
                string json = await response.Content.ReadAsStringAsync(cts.Token);
                Match title = Regex.Match(json, "\"title\":\"(.*?)\"", RegexOptions.Singleline);
                if (!title.Success) continue;
                string value = Regex.Unescape(title.Groups[1].Value).Trim();
                if (string.IsNullOrWhiteSpace(value)) continue;
                if (value.Length > 160) value = value[..157] + "…";
                return new LinkPreviewInfo(url, "youtube.com", value,
                    // maxresdefault is the true 16:9 thumbnail; the loader falls
                    // back to smaller sizes when a video has no high-res one.
                    $"https://i.ytimg.com/vi/{videoId}/maxresdefault.jpg");
            }
            catch
            {
                // Try the next client (direct, then local proxy).
            }
        }
        return null;
    }

    private static bool TryExtractPreviewTitle(string html, out string title)
    {
        title = string.Empty;
        string? raw = ExtractHtmlMeta(html, "og:title")
            ?? ExtractHtmlMeta(html, "title")
            ?? ExtractYouTubeTitle(html)
            ?? ExtractHtmlTitle(html);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        raw = WebUtility.HtmlDecode(raw).Trim();
        if (string.IsNullOrWhiteSpace(raw)) return false;
        // YouTube serves "<title> - YouTube" when it hides the real title.
        if (raw.EndsWith(" - YouTube", StringComparison.OrdinalIgnoreCase))
            raw = raw[..^" - YouTube".Length].Trim();
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (raw.Length > 160) raw = raw[..157] + "…";
        title = raw;
        return true;
    }

    /// <summary>Extracts the video id from youtube.com/watch?v=… and youtu.be/… links.</summary>
    private static string? YouTubeVideoId(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return null;
        if (uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase))
            return uri.AbsolutePath.Length > 1 ? uri.AbsolutePath[1..].Split('/')[0] : null;
        if (!uri.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase)) return null;
        foreach (string pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] keyValue = pair.Split('=', 2);
            if (keyValue.Length == 2 && keyValue[0] == "v" && keyValue[1].Length > 0) return keyValue[1];
        }
        return null;
    }

    /// <summary>Downloads the link preview thumbnail image; direct first, then the
    /// local proxy fallback (image CDNs are unreachable directly on VPN setups).</summary>
    internal async Task LoadLinkThumbnailAsync(MessageViewModel target, string url)
    {
        try
        {
            byte[]? bytes = await Task.Run(async () =>
            {
                // YouTube high-res thumbnails may not exist for every video —
                // fall back through smaller 16:9 sizes instead of 4:3 letterboxed.
                List<string> candidates = new();
                Match ytThumb = Regex.Match(url, @"^(https://i\.ytimg\.com/vi/[^/]+/)maxresdefault\.jpg$");
                if (ytThumb.Success)
                {
                    candidates.Add(ytThumb.Groups[1].Value + "mqdefault.jpg");
                    candidates.Add(ytThumb.Groups[1].Value + "hqdefault.jpg");
                }
                candidates.Add(url);

                // 404 (unavailable video) still serves a gray placeholder body,
                // so require a success status before using the bytes.
                foreach (HttpClient client in new[] { LinkPreviewClient, LinkPreviewProxyClient })
                {
                    foreach (string candidate in candidates)
                    {
                        try
                        {
                            using HttpResponseMessage response = await client.GetAsync(candidate);
                            if (response.IsSuccessStatusCode)
                                return await response.Content.ReadAsByteArrayAsync();
                        }
                        catch
                        {
                            // Try the next candidate / client.
                        }
                    }
                }
                return null;
            });
            if (bytes is null || bytes.Length == 0) return;
            Bitmap bitmap;
            using (MemoryStream stream = new(bytes))
                bitmap = new Bitmap(stream);
            Dispatcher.UIThread.Post(() =>
            {
                if (string.Equals(target.LinkPreview?.ThumbnailUrl, url, StringComparison.Ordinal))
                    target.SetPreviewThumbnail(bitmap);
            });
        }
        catch
        {
            // The card works without the image.
        }
    }

    private static async Task<string> FetchHtmlAsync(HttpClient client, Uri uri)
    {
        // HttpClient.Timeout stops once the response headers arrive (we use
        // ResponseHeadersRead); bound the body read as well so a stalled server
        // cannot hang the preview fetch.
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(8));
        using HttpResponseMessage response = await client.GetAsync(
            uri, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if (!response.IsSuccessStatusCode) return string.Empty;
        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is null || !mediaType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase)) return string.Empty;

        // Enough bytes for <head> metadata and YouTube's videoDetails block, which
        // sits ~1.4 MB into the page; large pages are abandoned early.
        const int maxBytes = 2 * 1024 * 1024;
        byte[] buffer = new byte[maxBytes];
        int total = 0;
        await using Stream stream = await response.Content.ReadAsStreamAsync();
        while (total < maxBytes)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total, maxBytes - total), cts.Token);
            if (read == 0) break;
            total += read;
        }
        return Encoding.UTF8.GetString(buffer, 0, total);
    }

    /// <summary>YouTube hides og:title from bots; the page JSON still has the title.</summary>
    private static string? ExtractYouTubeTitle(string html)
    {
        // videoDetails.title is a plain string on some page variants, {"simpleText"}
        // or {"runs":[{"text"...}]} on others; all sit close after "videoDetails".
        string[] patterns =
        {
            "\\\"videoDetails\\\".{0,800}?\\\"title\\\":\\\"(.*?)\\\"",
            "\\\"videoDetails\\\".{0,800}?\\\"simpleText\\\":\\\"(.*?)\\\"",
            "\\\"videoDetails\\\".{0,800}?\\\"runs\\\":\\[\\{\\\"text\\\":\\\"(.*?)\\\"",
        };
        foreach (string pattern in patterns)
        {
            Match match = Regex.Match(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value))
                return Regex.Unescape(match.Groups[1].Value);
        }
        return null;
    }

    private static string? ExtractHtmlMeta(string html, string property)
    {
        Match match = Regex.Match(html,
            $"<meta[^>]+(?:property|name)=[\"']{Regex.Escape(property)}[\"'][^>]*>",
            RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        Match content = Regex.Match(match.Value, "content=[\"']([^\"']*)[\"']", RegexOptions.IgnoreCase);
        return content.Success ? content.Groups[1].Value : null;
    }

    private static string? ExtractHtmlTitle(string html)
    {
        Match match = Regex.Match(html, "<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!match.Success) return null;
        string title = Regex.Replace(match.Groups[1].Value, "<[^>]+>", string.Empty);
        return title.Trim();
    }

    private string MessageDisplayText(ChatMessage message)
    {
        if (message.IsVoice)
        {
            VoicePayload? voice = message.ParseVoice();
            return voice is null ? "Voice message" : $"Voice note · {FormatDuration(voice.DurationSec)}";
        }
        if (message.IsCall) return CallTextFor(ReadCallPayload(message.Text));
        ParsedPoll? poll = message.ParsePoll();
        if (poll is not null) return "Poll: " + poll.Question;
        MediaPayload? media = message.ParseMedia();
        if (media is not null) return media.FileName;
        if (message.IsForwarded && !string.IsNullOrWhiteSpace(message.ForwardedFromText))
            return FormatForwardedText(message.ForwardedFromText!);
        return message.Text ?? string.Empty;
    }

    private static (string Status, int DurationSec) ReadCallPayload(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return ("ended", 0);
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return ("ended", 0);
            string status = root.TryGetProperty("status", out JsonElement statusNode)
                && statusNode.ValueKind == JsonValueKind.String
                    ? statusNode.GetString() ?? "ended"
                    : "ended";
            int duration = root.TryGetProperty("durationSec", out JsonElement durationNode)
                && durationNode.TryGetInt32(out int parsed)
                    ? Math.Max(0, parsed)
                    : 0;
            return (status, duration);
        }
        catch
        {
            return ("ended", 0);
        }
    }

    private static string CallTextFor((string Status, int DurationSec) call)
        => call.Status switch
        {
            "missed" => "Missed call",
            "declined" => "Call declined",
            "cancelled" => "Missed call",
            _ => call.DurationSec > 0 ? "Call ended · " + FormatDuration(call.DurationSec) : "Call ended"
        };

    private static string FormatForwardedText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string trimmed = text.Trim();
        if (trimmed.StartsWith('{')
            && trimmed.Contains("\"status\"", StringComparison.Ordinal)
            && trimmed.Contains("durationSec", StringComparison.Ordinal))
        {
            return CallTextFor(ReadCallPayload(trimmed));
        }
        return trimmed;
    }

    private string SenderName(ChatMessage message)
        => string.IsNullOrWhiteSpace(message.Sender.Nickname) ? message.Sender.Username : message.Sender.Nickname;

    private static string InitialFor(string value)
    {
        string trimmed = value.Trim();
        return trimmed.Length == 0 ? "?" : char.ToUpperInvariant(trimmed[0]).ToString();
    }

    /// <summary>Prefer the server-generated initial PNG when the user has no uploaded avatar.</summary>
    private static string? DisplayAvatar(string? generated, string? uploaded)
        => string.IsNullOrWhiteSpace(generated) ? uploaded : generated;

    /// <summary>Presence line for a peer: manual status while valid, otherwise online/last seen.</summary>
    private static string PeerStatusText(ChatSummary chat)
    {
        string? status = string.IsNullOrWhiteSpace(chat.PeerStatus) ? null : chat.PeerStatus;
        if (status is not null && chat.PeerStatusUntil is DateTimeOffset until && until <= DateTimeOffset.Now)
            status = null;
        return status switch
        {
            "online" => "Online",
            "idle" => "Idle",
            "dnd" => "Do Not Disturb",
            _ => chat.PeerOnline ? "Online" : PresenceText(chat.PeerLastSeenAt)
        };
    }

    private static string PresenceText(DateTimeOffset? lastSeenAt)
    {
        if (lastSeenAt is null) return "Last seen recently";
        TimeSpan delta = DateTimeOffset.UtcNow - lastSeenAt.Value;
        // "Just now" only for the first minute — after that show the real age,
        // otherwise an invisible user looks permanently "just now" for 5 minutes.
        if (delta < TimeSpan.FromMinutes(1)) return "Last seen just now";
        if (delta < TimeSpan.FromHours(1)) return $"Last seen {(int)delta.TotalMinutes}m ago";
        if (delta < TimeSpan.FromHours(24)) return $"Last seen {(int)delta.TotalHours}h ago";
        return "Last seen " + lastSeenAt.Value.LocalDateTime.ToString("d MMM", CultureInfo.InvariantCulture);
    }

    private static string FormatDaySeparator(DateTime day)
    {
        DateTime today = DateTime.Today;
        if (day.Date == today) return "Today";
        if (day.Date == today.AddDays(-1)) return "Yesterday";
        return day.ToString("d MMMM yyyy", CultureInfo.CurrentCulture);
    }

    private static string FormatDuration(int seconds)
        => $"{seconds / 60}:{seconds % 60:00}";

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB" };
        double value = bytes;
        int index = 0;
        while (value >= 1024 && index < units.Length - 1) { value /= 1024; index++; }
        return index == 0 ? $"{bytes} B" : $"{value:F1} {units[index]}";
    }

    private static string Shorten(string value, int max)
        => value.Length <= max ? value : value[..max] + "…";

    private static bool IsMediaKind(string? kind)
        => string.Equals(kind, "photo", StringComparison.OrdinalIgnoreCase)
           || string.Equals(kind, "video", StringComparison.OrdinalIgnoreCase)
           || string.Equals(kind, "file", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeCaptureMode(string? mode)
        => string.Equals(mode, "WGC", StringComparison.OrdinalIgnoreCase)
           || string.Equals(mode, "GDI", StringComparison.OrdinalIgnoreCase)
            ? mode!.ToUpperInvariant() : "Auto";

    private static string NormalizeQuality(string? quality)
        => quality?.Trim().ToLowerInvariant() switch
        {
            "720p" or "hd" or "standard" or "sd" or "960p" or "high" => "720p",
            "1440p" or "qhd" or "4k" or "uhd" or "2160p" => "1440p", // 4K removed: too heavy
            _ => "1080p"
        };

    private static SolidColorBrush BubbleBrush(bool dark, bool mine)
        => mine
            ? ThemeBrush(dark, 0xED, 0xED, 0xEF, 0x1A, 0x1A, 0x1E)
            : ThemeBrush(dark, 0x14, 0x14, 0x17, 0xFF, 0xFF, 0xFF);

    /// <summary>Embed card color: slightly offset from the bubble so a link preview
    /// card reads as part of the same bubble in both themes.</summary>
    public SolidColorBrush EmbedMineBrush { get; private set; } = new(Color.FromRgb(0xE0, 0xE0, 0xE4));
    public SolidColorBrush EmbedOtherBrush { get; private set; } = new(Color.FromRgb(0x1F, 0x1F, 0x24));
    public SolidColorBrush EmbedBorderMineBrush { get; private set; } = new(Color.FromRgb(0xC8, 0xC8, 0xCD));
    public SolidColorBrush EmbedBorderOtherBrush { get; private set; } = new(Color.FromRgb(0x2C, 0x2C, 0x31));

    private static SolidColorBrush ThemeBrush(bool dark, byte dr, byte dg, byte db, byte lr, byte lg, byte lb)
        => new(Color.FromRgb(
            dark ? dr : lr,
            dark ? dg : lg,
            dark ? db : lb));

    private void RefreshEmbedBrushes(bool dark)
    {
        // Embed cards offset slightly from the bubble color, per bubble side.
        EmbedMineBrush = new SolidColorBrush(dark ? Color.FromRgb(0xE0, 0xE0, 0xE4) : Color.FromRgb(0x26, 0x26, 0x2B));
        EmbedOtherBrush = new SolidColorBrush(dark ? Color.FromRgb(0x1F, 0x1F, 0x24) : Color.FromRgb(0xF0, 0xF0, 0xF2));
        EmbedBorderMineBrush = new SolidColorBrush(dark ? Color.FromRgb(0xC8, 0xC8, 0xCD) : Color.FromRgb(0x33, 0x33, 0x38));
        EmbedBorderOtherBrush = new SolidColorBrush(dark ? Color.FromRgb(0x2C, 0x2C, 0x31) : Color.FromRgb(0xE0, 0xE0, 0xE2));
    }

    private void RefreshBubbleBrushes()
    {
        foreach (MessageViewModel message in Messages) message.RefreshTheme();
        foreach (MessageViewModel message in PinnedMessages) message.RefreshTheme();
    }

    private static string? ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out JsonElement node) && node.ValueKind == JsonValueKind.String
            ? node.GetString()
            : null;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    public void ScrollToMessage(string messageId)
    {
        MessageViewModel? target = Messages.FirstOrDefault(m => m.Model.Id == messageId);
        target?.BeginHighlight();
        if (target is not null) _window.ScrollToMessage(target);
        else _window.ScrollToMessagesEnd();
    }

    private void Close()
        => _window.CloseWindowFromViewModel();

    // ---------- Nested view models ----------

    public sealed class ScreenShareItem : INotifyPropertyChanged
    {
        public ScreenShareItem(ScreenShareSource source) => Source = source;
        public ScreenShareSource Source { get; }
        public string Name => Source.Name;

        private Bitmap? _thumbnail;
        public Bitmap? Thumbnail
        {
            get => _thumbnail;
            set { if (SetProperty(ref _thumbnail, value)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasThumbnail))); }
        }
        public bool HasThumbnail => Thumbnail is not null;

        public event PropertyChangedEventHandler? PropertyChanged;
        private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return true;
        }
    }

    public sealed class ChatViewModel : INotifyPropertyChanged
    {
        private readonly MainViewModel _owner;
        private ChatSummary _model;
        private Bitmap? _avatar;
        private int _unread;
        private bool _typing;

        public ChatViewModel(MainViewModel owner, ChatSummary model)
        {
            _owner = owner;
            _model = model;
            _unread = model.UnreadCount;
            _typing = model.PeerTyping;
            MuteForCommand = new RelayCommand(p => _ = owner.MuteChatAsync(this, true, ParseMinutes(p as string)));
            UnmuteCommand = new RelayCommand(_ => _ = owner.MuteChatAsync(this, false, null));
        }

        private static int? ParseMinutes(string? text)
            => int.TryParse(text, out int minutes) && minutes > 0 ? minutes : null;

        public ChatSummary Model => _model;
        public string Title => _model.IsFavorites ? "Favorites" : _model.Title;
        public string Initial => _model.IsFavorites ? "★" : InitialFor(_model.Title);
        public string PreviewLine => _typing ? "typing…" : _model.PreviewLine;
        public string TimeText => _model.LastMessageAt?.LocalDateTime.ToString("HH:mm") ?? string.Empty;

        // Server sends short labels ("Photo"/"Video"/"File") for media messages;
        // show a small icon in front of them like a picture attachment preview.
        public bool HasPreviewIcon => !_typing && PreviewLine is "Photo" or "Video" or "File" or "Media";
        public MaterialIconKind PreviewIconKind => PreviewLine switch
        {
            "Video" => MaterialIconKind.VideoOutline,
            "File" => MaterialIconKind.FileOutline,
            _ => MaterialIconKind.ImageOutline,
        };
        public bool IsFavorites => _model.IsFavorites;
        public bool IsOnline => _model.PeerOnline;
        /// <summary>Color of the presence dot in the chat list: green/amber/red by peer status.</summary>
        public IBrush PresenceBrush => _model.PeerStatus switch
        {
            "idle" => StatusIdleBrush,
            "dnd" => StatusDndBrush,
            _ => StatusOnlineBrush,
        };
        public bool IsTyping => _typing;
        public bool HasUnread => _unread > 0;
        public string UnreadText => _unread > 99 ? "99+" : _unread.ToString(CultureInfo.InvariantCulture);
        public bool IsPinned => _model.Pinned;
        public bool IsMuted => _model.Muted;
        public string PinMenuHeader => _model.Pinned ? "Unpin chat" : "Pin chat";
        public string MuteMenuHeader => _model.Muted ? "Unmute" : "Mute";

        /// <summary>Human-readable time left while the chat is muted, e.g. "2h 13m left".</summary>
        public string MuteRemainingText
        {
            get
            {
                if (!_model.Muted) return string.Empty;
                if (_model.MutedUntil is null) return "Muted until I turn it back";
                TimeSpan left = _model.MutedUntil.Value - DateTimeOffset.Now;
                if (left <= TimeSpan.Zero) return "Mute expired";
                string text = left.TotalHours >= 1
                    ? $"{(int)left.TotalHours}h {left.Minutes}m"
                    : $"{(int)left.TotalMinutes}m";
                return $"Muted, {text} left";
            }
        }

        public Brush PreviewBrush => _typing || _unread > 0 ? _owner.AccentBrush : _owner.MutedBrush;
        public Bitmap? Avatar => _avatar;
        public bool HasAvatar => _avatar is not null;

        public void Update(ChatSummary model)
        {
            _model = model;
            _typing = model.PeerTyping;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Initial));
            OnPropertyChanged(nameof(PreviewLine));
            OnPropertyChanged(nameof(HasPreviewIcon));
            OnPropertyChanged(nameof(PreviewIconKind));
            OnPropertyChanged(nameof(TimeText));
            OnPropertyChanged(nameof(IsFavorites));
            OnPropertyChanged(nameof(IsOnline));
            OnPropertyChanged(nameof(PresenceBrush));
            OnPropertyChanged(nameof(IsTyping));
            OnPropertyChanged(nameof(HasUnread));
            OnPropertyChanged(nameof(UnreadText));
            OnPropertyChanged(nameof(IsPinned));
            OnPropertyChanged(nameof(IsMuted));
            OnPropertyChanged(nameof(PinMenuHeader));
            OnPropertyChanged(nameof(MuteMenuHeader));
            OnPropertyChanged(nameof(MuteRemainingText));
        }

        /// <summary>Commands for the chat row context menu; they delegate to the owner.</summary>
        public ICommand TogglePinCommand => _owner.ToggleChatPinCommand;
        public ICommand DeleteChatCommand => _owner.DeleteChatCommand;
        public ICommand CopyChatIdCommand => _owner.CopyChatIdCommand;
        public ICommand StartCallCommand => _owner.StartCallFromChatCommand;

        /// <summary>Mute forever (parameter ignored) or for N minutes ("30", "60", "480", "1440").</summary>
        public ICommand MuteForCommand { get; }
        public ICommand UnmuteCommand { get; }

        /// <summary>Hook for the presence ticker: keeps list-row presence fresh.</summary>
        public void RaisePresenceAged()
        {
            OnPropertyChanged(nameof(PresenceBrush));
        }

        public void SetUnread(int count)
        {
            _unread = count;
            OnPropertyChanged(nameof(HasUnread));
            OnPropertyChanged(nameof(UnreadText));
            OnPropertyChanged(nameof(PreviewBrush));
        }

        public void ClearUnread() => SetUnread(0);

        public void SetTyping(bool typing)
        {
            _typing = typing;
            OnPropertyChanged(nameof(IsTyping));
            OnPropertyChanged(nameof(PreviewLine));
            OnPropertyChanged(nameof(HasPreviewIcon));
            OnPropertyChanged(nameof(PreviewIconKind));
            OnPropertyChanged(nameof(PreviewBrush));
        }

        public void SetAvatar(Bitmap bitmap)
        {
            _avatar = bitmap;
            OnPropertyChanged(nameof(Avatar));
            OnPropertyChanged(nameof(HasAvatar));
        }

        public void RefreshTheme() => OnPropertyChanged(nameof(PreviewBrush));

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged(string name)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class UserSearchResultViewModel : INotifyPropertyChanged
    {
        private Bitmap? _avatar;

        public UserSearchResultViewModel(MainViewModel owner, UserProfile user)
        {
            Model = user;
            StartCommand = new RelayCommand(_ => owner.StartChatWithUserAsync(user.Username));
            _ = owner.LoadUserAvatarAsync(this, user);
        }

        public UserProfile Model { get; }
        public ICommand StartCommand { get; }
        public string Title => string.IsNullOrWhiteSpace(Model.Nickname) ? "@" + Model.Username : Model.Nickname;
        public string Subtitle => "@" + Model.Username;
        public string Initial => InitialFor(Title);
        public Bitmap? Avatar => _avatar;
        public bool HasAvatar => _avatar is not null;

        public void SetAvatar(Bitmap bitmap)
        {
            _avatar = bitmap;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Avatar)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasAvatar)));
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed class MessageViewModel : INotifyPropertyChanged
    {
        private readonly MainViewModel _owner;
        private readonly ParsedPoll? _poll;
        private readonly MediaPayload? _media;
        private readonly (string Status, int DurationSec) _call;
        private Bitmap? _senderAvatar;
        private static readonly Dictionary<string, SolidColorBrush> FileBadgeBrushes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["apk"] = new(Color.FromRgb(0xE8, 0x89, 0x0C)),
            ["pdf"] = new(Color.FromRgb(0xD1, 0x34, 0x38)),
            ["doc"] = new(Color.FromRgb(0x2B, 0x6C, 0xB0)),
            ["docx"] = new(Color.FromRgb(0x2B, 0x6C, 0xB0)),
            ["rtf"] = new(Color.FromRgb(0x2B, 0x6C, 0xB0)),
            ["xls"] = new(Color.FromRgb(0x21, 0x7A, 0x45)),
            ["xlsx"] = new(Color.FromRgb(0x21, 0x7A, 0x45)),
            ["csv"] = new(Color.FromRgb(0x21, 0x7A, 0x45)),
            ["ppt"] = new(Color.FromRgb(0xB7, 0x79, 0x1F)),
            ["pptx"] = new(Color.FromRgb(0xB7, 0x79, 0x1F)),
            ["zip"] = new(Color.FromRgb(0x6B, 0x46, 0xC1)),
            ["7z"] = new(Color.FromRgb(0x6B, 0x46, 0xC1)),
            ["rar"] = new(Color.FromRgb(0x6B, 0x46, 0xC1)),
            ["tar"] = new(Color.FromRgb(0x6B, 0x46, 0xC1)),
            ["gz"] = new(Color.FromRgb(0x6B, 0x46, 0xC1)),
            ["mp3"] = new(Color.FromRgb(0x0E, 0x74, 0x90)),
            ["ogg"] = new(Color.FromRgb(0x0E, 0x74, 0x90)),
            ["wav"] = new(Color.FromRgb(0x0E, 0x74, 0x90)),
            ["m4a"] = new(Color.FromRgb(0x0E, 0x74, 0x90)),
            ["flac"] = new(Color.FromRgb(0x0E, 0x74, 0x90)),
            ["txt"] = new(Color.FromRgb(0x47, 0x55, 0x69)),
            ["json"] = new(Color.FromRgb(0x47, 0x55, 0x69)),
            ["xml"] = new(Color.FromRgb(0x47, 0x55, 0x69)),
            ["yaml"] = new(Color.FromRgb(0x47, 0x55, 0x69)),
            ["yml"] = new(Color.FromRgb(0x47, 0x55, 0x69)),
            ["exe"] = new(Color.FromRgb(0x43, 0x38, 0xCA)),
            ["msi"] = new(Color.FromRgb(0x43, 0x38, 0xCA)),
        };

        private Bitmap? _thumbnail;
        private bool _listened;
        private readonly ObservableCollection<VoiceBarViewModel> _voiceBars = new();
        private readonly double _voiceFallbackDurationSec;
        private double _voicePositionSec;
        private double _voiceDurationSec;
        private double _voiceProgressRatio;
        private double _voiceTrackWidth = 180;
        private bool _voiceActive;
        private bool _voicePlaying;
        private string _voiceSpeedText = "1x";
        private MaterialIconKind _voicePlayIconKind = MaterialIconKind.Play;
        private bool _showDaySeparator;
        private string _daySeparator = string.Empty;
        private bool _isGroupStart;
        private bool _isGroupEnd;
        private bool _isUploading;
        private double _uploadProgressRatio;

        public MessageViewModel(MainViewModel owner, ChatMessage model)
        {
            _owner = owner;
            Model = model;
            _poll = model.ParsePoll();
            // Voice notes have their own bubble. Their JSON also parses as a generic
            // file payload, so keep voice out of the media-card path entirely.
            _media = model.IsVoice ? null : model.ParseMedia();
            _call = model.IsCall ? ReadCallPayload(model.Text) : ("ended", 0);
            _voiceFallbackDurationSec = model.ParseVoice()?.DurationSec ?? 0;
            _voiceSpeedText = FormatVoiceSpeed(owner.GetVoiceSpeed());

            if (model.IsVoice || IsAudioAttachment)
            {
                // Deterministic decoration: the same message always gets the same bars.
                int seed = 17;
                foreach (char c in model.Id) seed = unchecked(seed * 31 + c);
                var random = new Random(seed);
                for (int i = 0; i < 32; i++)
                    _voiceBars.Add(new VoiceBarViewModel(4 + random.NextDouble() * 16, 0.45, BubbleAccentBrush));
            }

            ReplyCommand = new RelayCommand(_ => owner.SetReplyTarget(model));
            EditCommand = new RelayCommand(_ => owner.BeginEdit(model));
            PinCommand = new RelayCommand(_ => owner.PinAsync(this, pinned: true));
            UnpinCommand = new RelayCommand(_ => owner.PinAsync(this, pinned: false));
            ForwardCommand = new RelayCommand(_ => owner.OpenForward(this));
            DeleteCommand = new RelayCommand(_ => owner.DeleteAsync(this));
            CopyCommand = new RelayCommand(_ => owner.CopyAsync(this));
            OpenMediaCommand = new RelayCommand(_ => owner.OpenMedia(this));
            ToggleVoiceCommand = new RelayCommand(_ => owner.ToggleVoicePlayAsync(this));
            DownloadMediaCommand = new RelayCommand(_ => _ = owner.DownloadMediaAsync(this));
            EndPollCommand = new RelayCommand(_ => _ = owner.EndPollAsync(this));
            RevoteCommand = new RelayCommand(_ => _ = owner.WithdrawPollVoteAsync(this));
            CycleVoiceSpeedCommand = new RelayCommand(_ => owner.CycleVoiceSpeed());
            ShowPinnedCommand = new RelayCommand(_ => owner.ScrollToMessage(model.Id));
            // Расшифровка голосового (Vosk на сервере).
            RequestTranscriptCommand = new RelayCommand(_ => _ = owner.RequestTranscriptAsync(this));

            PollOptions = new ObservableCollection<PollOptionViewModel>();
            if (_poll is not null)
            {
                foreach (PollOption option in _poll.PollOptions)
                    PollOptions.Add(new PollOptionViewModel(this, option, 0, null));
            }
        }

        public ChatMessage Model { get; }
        public string Id => Model.Id;
        public ObservableCollection<PollOptionViewModel> PollOptions { get; }

        public ICommand ReplyCommand { get; }
        public ICommand EditCommand { get; }
        public ICommand PinCommand { get; }
        public ICommand UnpinCommand { get; }
        public ICommand ForwardCommand { get; }
        public ICommand DeleteCommand { get; }
        public ICommand CopyCommand { get; }
        public ICommand OpenMediaCommand { get; }
        public ICommand ToggleVoiceCommand { get; }
        public ICommand DownloadMediaCommand { get; }
        public ICommand EndPollCommand { get; }
        public ICommand RevoteCommand { get; }
        public ICommand CycleVoiceSpeedCommand { get; }
        public ICommand ShowPinnedCommand { get; }

        public bool ShowDaySeparator { get => _showDaySeparator; set => SetProperty(ref _showDaySeparator, value, nameof(ShowDaySeparator)); }
        public string DaySeparator { get => _daySeparator; set => SetProperty(ref _daySeparator, value, nameof(DaySeparator)); }
        public bool IsGroupStart { get => _isGroupStart; set => SetProperty(ref _isGroupStart, value, nameof(IsGroupStart)); }
        public bool IsGroupEnd { get => _isGroupEnd; set => SetProperty(ref _isGroupEnd, value, nameof(IsGroupEnd)); }

        public Thickness GroupMargin => new(0, ShowDaySeparator ? 2 : 6, 0, 0);
        public CornerRadius BubbleCornerRadius => IsMine
            ? new CornerRadius(14, 4, 14, 14)
            : new CornerRadius(4, 14, 14, 14);

        public bool IsMine => string.Equals(Model.Sender.Id, _owner.User.Id, StringComparison.Ordinal);
        public bool IsNotMine => !IsMine;
        public HorizontalAlignment BubbleAlignment => IsMine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        public Brush BubbleBrush => IsMine ? _owner.MineBubbleBrush : _owner.OtherBubbleBrush;
        public Brush BubbleForegroundBrush => IsMine ? _owner.PrimaryForegroundBrush : _owner.TextBrush;
        public Brush BubbleMutedBrush => IsMine ? _owner.PrimaryForegroundBrush : _owner.MutedBrush;
        public Brush BubbleAccentBrush => IsMine ? _owner.PrimaryForegroundBrush : _owner.AccentBrush;
        public Brush BubbleBorderBrush => IsHighlighted
            ? HighlightBorderBrush
            : IsMine ? _owner.PrimaryBrush : _owner.BorderAccentBrush;
        /// <summary>Amber flash while jumping to this message from the pinned bar —
        /// distinct from both the own-bubble green and the pinned accent border.
        /// Applied through the BorderBrush/Thickness bindings: a style setter would
        /// lose to the template's local values.</summary>
        private static readonly Brush HighlightBorderBrush =
            new SolidColorBrush(Color.FromRgb(0xF0, 0xB2, 0x32));
        public Thickness BubbleBorderThickness => IsHighlighted ? new Thickness(2) : new Thickness(1);
        public Brush BubbleEmbedBrush => IsMine ? _owner.EmbedMineBrush : _owner.EmbedOtherBrush;
        public Brush BubbleEmbedBorderBrush => IsMine ? _owner.EmbedBorderMineBrush : _owner.EmbedBorderOtherBrush;

        /// <summary>Inline previews pause while the full player overlay is open,
        /// while the message is still uploading and while the window has no focus
        /// (the user is gaming — looping previews must not eat the machine).</summary>
        public bool InlinePreviewsEnabled => !_owner.IsMediaPreviewOpen && _owner.IsWindowActive && !IsUploading;
        public string TimeText => Model.CreatedAt.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        public string SenderLine => IsMine ? "You" : string.IsNullOrWhiteSpace(Model.Sender.Nickname) ? Model.Sender.Username : Model.Sender.Nickname;
        public string SenderName => string.IsNullOrWhiteSpace(Model.Sender.Nickname) ? Model.Sender.Username : Model.Sender.Nickname;
        public string SenderInitial => InitialFor(SenderName);
        public Bitmap? SenderAvatar => _senderAvatar;
        public bool HasSenderAvatar => _senderAvatar is not null;
        public bool ShowSenderLine => false;
        public bool ShowPeerAvatar => IsNotMine;

        private bool _isHighlighted;
        private DispatcherTimer? _highlightTimer;
        /// <summary>Flash highlight while the view scrolls to this message from the pinned bar.</summary>
        public bool IsHighlighted
        {
            get => _isHighlighted;
            private set
            {
                if (SetProperty(ref _isHighlighted, value))
                {
                    OnPropertyChanged(nameof(BubbleBorderBrush));
                    OnPropertyChanged(nameof(BubbleBorderThickness));
                }
            }
        }

        // ---------- расшифровка голосового (Vosk на сервере) ----------

        private bool _isTranscriptBusy;
        private string? _transcriptText;
        private string _transcriptSource = "none";

        public bool IsTranscriptBusy { get => _isTranscriptBusy; private set => SetProperty(ref _isTranscriptBusy, value); }

        /// <summary>null — ещё не запрашивали; "" — речь не распознана.</summary>
        public string? TranscriptText
        {
            get => _transcriptText;
            private set
            {
                if (SetProperty(ref _transcriptText, value))
                {
                    OnPropertyChanged(nameof(HasTranscript));
                    OnPropertyChanged(nameof(ShowTranscriptButton));
                    OnPropertyChanged(nameof(ShowTranscriptHint));
                }
            }
        }

        public string TranscriptSource
        {
            get => _transcriptSource;
            private set => SetProperty(ref _transcriptSource, value);
        }

        public bool HasTranscript => !string.IsNullOrEmpty(_transcriptText);
        public bool ShowTranscriptButton => !IsTranscriptBusy && (_transcriptText is null || string.IsNullOrEmpty(_transcriptText));
        public bool ShowTranscriptHint => _transcriptText == string.Empty && !IsTranscriptBusy;
        public bool IsVoiceOrAudio => IsVoice || IsAudioAttachment;

        public void SetTranscriptBusy(bool busy) => IsTranscriptBusy = busy;

        public void SetTranscriptEmpty() => SetTranscript(string.Empty, "none");

        public void SetTranscript(string text, string source)
        {
            TranscriptSource = source;
            TranscriptText = text ?? string.Empty;
        }

        public ICommand RequestTranscriptCommand { get; }

        public void BeginHighlight()
        {
            IsHighlighted = true;
            _highlightTimer?.Stop();
            _highlightTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(1800), DispatcherPriority.Background,
                (_, _) => { _highlightTimer?.Stop(); IsHighlighted = false; });
            _highlightTimer.Start();
        }
        public string DisplayText => _owner.MessageDisplayText(Model);
        public bool IsCall => Model.IsCall;
        public bool IsMissedCall => IsCall && _call.Status is "missed" or "declined" or "cancelled";
        public string CallText => IsCall ? CallTextFor(_call) : string.Empty;
        public string CallTitle => IsCall
            ? (IsMissedCall ? "Missed call" : _call.Status == "declined" ? "Call declined" : "Call ended")
            : string.Empty;
        public string CallSubtitle
        {
            get
            {
                if (!IsCall) return string.Empty;
                string who = SenderName;
                if (IsMissedCall) return "From " + who;
                if (_call.Status == "declined") return "By " + who;
                if (_call.DurationSec > 0) return "Duration " + FormatDuration(_call.DurationSec);
                return "With " + who;
            }
        }
        public MaterialIconKind CallIconKind => IsMissedCall ? MaterialIconKind.PhoneMissed : MaterialIconKind.Phone;
        public Brush CallAccentBrush => IsMissedCall ? _owner.DangerBrush : _owner.AccentBrush;
        public bool ShowText => _poll is null && _media is null && !Model.IsVoice
            && !IsCall && !string.IsNullOrWhiteSpace(Model.Text);

        // Rich text: @mentions and links become clickable inline elements.
        public IReadOnlyList<MessageSegment> TextSegments => BuildTextSegments(Model.Text);
        public ICommand OpenMentionCommand => _owner.OpenMentionCommand;
        public ICommand OpenLinkCommand => _owner.OpenLinkCommand;

        public LinkPreviewInfo? LinkPreview { get; private set; }
        public bool HasLinkPreview => LinkPreview is not null;
        public bool HasLinkPreviewTitle => !string.IsNullOrWhiteSpace(LinkPreview?.Title);
        internal bool LinkPreviewLoading { get; set; }

        internal void SetLinkPreview(LinkPreviewInfo info)
        {
            LinkPreview = info;
            OnPropertyChanged(nameof(LinkPreview));
            OnPropertyChanged(nameof(HasLinkPreview));
            OnPropertyChanged(nameof(HasLinkPreviewTitle));
            if (!string.IsNullOrWhiteSpace(info.ThumbnailUrl))
                _ = _owner.LoadLinkThumbnailAsync(this, info.ThumbnailUrl);
        }

        /// <summary>Thumbnail image for the link preview card (YouTube and og:image sites).</summary>
        public Bitmap? PreviewThumbnail { get; private set; }
        public bool HasPreviewThumbnail => PreviewThumbnail is not null;

        internal void SetPreviewThumbnail(Bitmap bitmap)
        {
            PreviewThumbnail = bitmap;
            OnPropertyChanged(nameof(PreviewThumbnail));
            OnPropertyChanged(nameof(HasPreviewThumbnail));
        }

        public bool IsForwarded => Model.IsForwarded;
        public string ForwardedHeader => "Forwarded from " + (Model.ForwardedFromSenderNickname ?? "unknown");
        public string ForwardedText => FormatForwardedText(Model.ForwardedFromText);

        public bool HasReply => Model.ReplyTo is not null;
        public string ReplySender => Model.ReplyTo?.SenderNickname ?? string.Empty;
        public string ReplyText => FormatForwardedText(Model.ReplyTo?.Text);

        public bool HasPoll => _poll is not null;
        public string PollQuestion => _poll?.Question ?? string.Empty;
        public string? PollId => _poll?.PollId;

        /// <summary>Called by the option rows' vote buttons.</summary>
        internal void VoteFor(string optionId)
        {
            if (_poll is not null) _owner.VotePollAsync(this, _poll.PollId, optionId);
        }

        // Live poll state, refreshed from the server without reloading the chat.
        private bool _pollClosed;
        private string? _myVoteOptionId;
        private int _pollTotalVotes;

        public bool IsPollClosed => _pollClosed;
        /// <summary>Only the poll's creator can end it.</summary>
        public bool CanEndPoll => HasPoll && IsMine && !_pollClosed
            && !Model.Id.StartsWith("local:", StringComparison.Ordinal);
        /// <summary>Re-vote appears for those who already voted while the poll is open.</summary>
        public bool CanRevote => HasPoll && !_pollClosed && _myVoteOptionId is not null
            && !Model.Id.StartsWith("local:", StringComparison.Ordinal);

        /// <summary>Applies live poll state (counts, voters, my vote, closed) to the
        /// card in place; option view models are mutated, not rebuilt.</summary>
        public void ApplyPollState(PollDto state)
        {
            _pollClosed = state.Closed;
            _myVoteOptionId = state.MyVoteOptionId;
            _pollTotalVotes = state.TotalVotes;

            bool sameSet = PollOptions.Count == state.Options.Count;
            if (sameSet)
            {
                for (int i = 0; i < state.Options.Count; i++)
                {
                    if (PollOptions[i].OptionId != state.Options[i].Id) { sameSet = false; break; }
                }
            }
            if (sameSet)
            {
                for (int i = 0; i < state.Options.Count; i++)
                    PollOptions[i].Update(state.Options[i], state.TotalVotes, _myVoteOptionId);
            }
            else
            {
                PollOptions.Clear();
                foreach (PollOption option in state.Options)
                    PollOptions.Add(new PollOptionViewModel(this, option, state.TotalVotes, _myVoteOptionId));
            }
            OnPropertyChanged(nameof(IsPollClosed));
            OnPropertyChanged(nameof(CanEndPoll));
            OnPropertyChanged(nameof(CanRevote));
            OnPropertyChanged(nameof(PollFooter));
        }

        public string PollFooter
        {
            get
            {
                if (_poll is null) return string.Empty;
                int total = _pollTotalVotes;
                string votes = total == 0 ? "No votes yet" : $"{total} vote{(total == 1 ? string.Empty : "s")}";
                return _pollClosed ? votes + " · Final results" : votes + " · Tap to vote";
            }
        }
        public bool HasMedia => _media is not null && IsMediaKind(_media.Kind);
        public bool HasMediaAndNotVideo => HasMedia && !IsVideo;

        /// <summary>Local cached file for the inline native video preview; null until ready.</summary>
        public string? InlineVideoUrl
        {
            get => _inlineVideoUrl;
            set
            {
                if (_inlineVideoUrl == value) return;
                _inlineVideoUrl = value;
                OnPropertyChanged(nameof(InlineVideoUrl));
                OnPropertyChanged(nameof(IsMediaDownloaded));
                OnPropertyChanged(nameof(IsMediaDownloadPending));
                OnPropertyChanged(nameof(NeedsDownload));
                OnPropertyChanged(nameof(IsMediaLoading));
                OnPropertyChanged(nameof(IsThumbLoading));
            }
        }
        private string? _inlineVideoUrl;
        public bool IsVideo => HasMedia
            && (string.Equals(_media!.Kind, "video", StringComparison.OrdinalIgnoreCase)
                || _media.Mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
                || new[] { ".mp4", ".webm", ".mov", ".avi", ".mkv" }
                    .Contains(Path.GetExtension(_media.FileName).ToLowerInvariant()));
        public bool IsPhoto => HasMedia && !IsVideo
            && (string.Equals(_media!.Kind, "photo", StringComparison.OrdinalIgnoreCase)
                || _media.Mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                || new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp" }
                    .Contains(Path.GetExtension(_media.FileName).ToLowerInvariant()));
        public bool IsFileCard => HasMedia && !IsPhoto && !IsVideo;

        // ---------- Text file preview ----------
        // Only text files get a content preview; every other non-media file stays
        // a compact badge card. Audio attachments already render as players.
        private static readonly HashSet<string> TextFileExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".md", ".log", ".json", ".xml", ".yaml", ".yml", ".csv", ".ini", ".cfg",
            ".cs", ".js", ".ts", ".py", ".java", ".html", ".css", ".sql", ".bat", ".sh", ".ps1"
        };

        public bool IsTextFile => IsFileCard
            && TextFileExtensions.Contains(Path.GetExtension(_media!.FileName));

        private string _textPreview = string.Empty;
        public string TextPreview => _textPreview;
        public bool HasTextPreview => _textPreview.Length > 0;

        public void SetTextPreview(string text)
        {
            _textPreview = text;
            OnPropertyChanged(nameof(TextPreview));
            OnPropertyChanged(nameof(HasTextPreview));
        }

        public string MediaFileName => _media?.FileName ?? string.Empty;
        public string MediaMeta => _media is null ? string.Empty : $"{_media.Kind} · {FormatSize(_media.SizeBytes)}";
        public Bitmap? Thumbnail => _thumbnail;
        public bool HasThumbnail => _thumbnail is not null;
        public bool HasNoThumbnail => _thumbnail is null;

        private bool _thumbnailFailed;
        /// <summary>Spinner state: thumbnail still downloading / decoding.</summary>
        public bool IsMediaLoading => !HasThumbnail && !_thumbnailFailed
            && !(NeedsDownload && !IsDownloading);
        /// <summary>Spinner shows while the media uploads to the server, downloads on
        /// request, or the thumbnail loads; failed: placeholder instead of an endless
        /// spinner.</summary>
        public bool IsMediaSpinnerActive => IsUploading || IsDownloading || IsMediaLoading;
        /// <summary>Plain (percent-less) spinner: only while a thumbnail loads and no
        /// transfer overlay with its own spinner is shown.</summary>
        public bool IsThumbLoading => IsMediaLoading && !IsUploading && !IsDownloading;
        /// <summary>Thumbnail never arrived (download/decode failed): show a
        /// placeholder instead of an endless spinner, and let the user open the
        /// media in the preview anyway.</summary>
        public bool IsMediaLoadFailed => _thumbnailFailed && !HasThumbnail;

        internal void MarkThumbnailFailed()
        {
            if (_thumbnailFailed) return;
            _thumbnailFailed = true;
            OnPropertyChanged(nameof(IsMediaLoading));
            OnPropertyChanged(nameof(IsMediaSpinnerActive));
            OnPropertyChanged(nameof(IsThumbLoading));
            OnPropertyChanged(nameof(IsMediaLoadFailed));
        }

        // ---------- Download-on-demand state (auto-download media setting) ----------

        private bool _isDownloading;
        private double _downloadProgressRatio;
        private string? _localMediaPath;

        /// <summary>Audio attachment (mp3/wav/...) — rendered and played like a voice note.</summary>
        public bool IsAudioAttachment => HasMedia && !IsPhoto && !IsVideo && IsAudioMediaFile(_media!);

        /// <summary>Media content is not on disk yet and auto-download is off.</summary>
        public bool NeedsDownload => HasMedia && !_owner.AutoDownloadMedia
            && _localMediaPath is null && !HasThumbnail && InlineVideoUrl is null;
        /// <summary>Voice notes download on demand too when auto-download is off.</summary>
        public bool NeedsVoiceDownload => !_owner.AutoDownloadMedia && Model.IsVoice
            && _localMediaPath is null;
        public bool IsDownloading => _isDownloading;
        public string? LocalMediaPath => _localMediaPath;
        public bool IsMediaDownloaded => _localMediaPath is not null
            || HasThumbnail || InlineVideoUrl is not null;
        /// <summary>Photo/video card placeholder shown instead of content until the
        /// user taps to download.</summary>
        public bool IsMediaDownloadPending => NeedsDownload && !IsDownloading && !IsUploading;

        /// <summary>File-card download/open button (only when auto-download is off).</summary>
        public bool ShowFileDownloadButton => IsFileCard && !_owner.AutoDownloadMedia;
        public MaterialIconKind FileDownloadIconKind => _localMediaPath is not null
            ? MaterialIconKind.FolderOpen : MaterialIconKind.Download;

        private static bool IsAudioMediaFile(MediaPayload media)
            => media.Mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
               || new[] { ".mp3", ".ogg", ".oga", ".wav", ".m4a", ".flac", ".aac", ".opus", ".wma" }
                   .Contains(Path.GetExtension(media.FileName).ToLowerInvariant());

        /// <summary>Media bleeds to the bubble edges — no card inside the card.
        /// Top bleeds too when the media is the first element (like Telegram);
        /// with a forwarded header or reply above it stays padded.</summary>
        public Thickness MediaMargin => new(-12, IsForwarded || HasReply ? 0 : -9, -12, 0);
        public string MediaSizeText => _media is null ? string.Empty : FormatSize(_media.SizeBytes);

        public void BeginDownload()
        {
            if (_isDownloading) return;
            _isDownloading = true;
            ResetTransferEta();
            OnDownloadStateChanged();
        }

        public void SetDownloadProgress(double ratio)
        {
            _isDownloading = true;
            _downloadProgressRatio = Math.Clamp(ratio, 0, 1);
            UpdateTransferEta(_downloadProgressRatio);
            OnPropertyChanged(nameof(IsDownloading));
            OnPropertyChanged(nameof(DownloadProgressText));
            OnPropertyChanged(nameof(TransferPercentText));
            OnPropertyChanged(nameof(TransferStatusText));
        }

        public void SetDownloaded(string localPath)
        {
            _localMediaPath = localPath;
            _isDownloading = false;
            _downloadProgressRatio = 1;
            OnDownloadStateChanged();
        }

        public void MarkDownloadFailed()
        {
            _isDownloading = false;
            _downloadProgressRatio = 0;
            OnDownloadStateChanged();
        }

        private void OnDownloadStateChanged()
        {
            OnPropertyChanged(nameof(IsDownloading));
            OnPropertyChanged(nameof(IsMediaDownloaded));
            OnPropertyChanged(nameof(IsMediaDownloadPending));
            OnPropertyChanged(nameof(NeedsDownload));
            OnPropertyChanged(nameof(NeedsVoiceDownload));
            OnPropertyChanged(nameof(IsMediaLoading));
            OnPropertyChanged(nameof(IsMediaSpinnerActive));
            OnPropertyChanged(nameof(IsThumbLoading));
            OnPropertyChanged(nameof(ShowFileDownloadButton));
            OnPropertyChanged(nameof(FileDownloadIconKind));
            OnPropertyChanged(nameof(VoiceButtonIconKind));
            OnPropertyChanged(nameof(TransferStatusText));
        }

        // ---------- Shared upload/download progress + ETA ----------

        private DateTime _transferLastUtc;
        private double _transferLastRatio;
        private double _transferEtaSec = -1;

        private void ResetTransferEta()
        {
            _transferLastUtc = default;
            _transferLastRatio = 0;
            _transferEtaSec = -1;
        }

        private void UpdateTransferEta(double ratio)
        {
            DateTime now = DateTime.UtcNow;
            if (_transferLastUtc == default)
            {
                _transferLastUtc = now;
                _transferLastRatio = ratio;
                return;
            }
            double dt = (now - _transferLastUtc).TotalSeconds;
            if (dt < 0.25 || ratio <= _transferLastRatio + 0.0005) return;
            double speed = (ratio - _transferLastRatio) / dt;
            if (speed > 1e-6) _transferEtaSec = (1 - ratio) / speed;
            _transferLastUtc = now;
            _transferLastRatio = ratio;
        }

        private string EtaText
        {
            get
            {
                if (_transferEtaSec < 0) return string.Empty;
                return _transferEtaSec < 45
                    ? $"~{Math.Max(1, (int)Math.Round(_transferEtaSec))} s"
                    : $"~{(int)(_transferEtaSec / 60)}:{(int)_transferEtaSec % 60:00}";
            }
        }

        public bool IsMediaTransferActive => IsUploading || IsDownloading;
        public string DownloadProgressText => $"{Math.Round(_downloadProgressRatio * 100)}%";
        public string TransferPercentText => IsUploading ? UploadProgressText : DownloadProgressText;
        /// <summary>"42% · 12.3 / 40 MB · ~8 s" for the transfer overlay and rows.</summary>
        public string TransferStatusText
        {
            get
            {
                double ratio = IsUploading ? _uploadProgressRatio : _downloadProgressRatio;
                long total = _media?.SizeBytes ?? 0;
                string pct = $"{Math.Round(ratio * 100)}%";
                string size = total > 0
                    ? $"{FormatSize((long)(total * ratio))} / {FormatSize(total)}"
                    : string.Empty;
                string eta = EtaText;
                string text = size.Length > 0 ? $"{pct} · {size}" : pct;
                return eta.Length > 0 ? $"{text} · {eta}" : text;
            }
        }

        // Media cards scale with the media resolution (like the preview), within a
        // fixed box — not a fixed-size card for every photo and video.
        private double _mediaCardWidth = 392;
        private double _mediaCardHeight = 220;
        public double MediaCardWidth => _mediaCardWidth;
        public double MediaCardHeight => _mediaCardHeight;

        private void UpdateMediaCardSize()
        {
            const double maxW = 392, maxH = 300, minH = 110;
            double w = maxW, h = 220; // 16:9 default while the thumbnail is loading
            if (_thumbnail is { } bmp && bmp.PixelSize.Width > 0 && bmp.PixelSize.Height > 0)
            {
                double aspect = (double)bmp.PixelSize.Width / bmp.PixelSize.Height;
                h = Math.Clamp(maxW / aspect, minH, maxH);
                w = Math.Min(maxW, h * aspect);
            }
            _mediaCardWidth = Math.Round(w);
            _mediaCardHeight = Math.Round(h);
            OnPropertyChanged(nameof(MediaCardWidth));
            OnPropertyChanged(nameof(MediaCardHeight));
        }

        private string FileExtension
        {
            get
            {
                string name = _media?.FileName ?? string.Empty;
                int dot = name.LastIndexOf('.');
                return dot >= 0 && dot < name.Length - 1
                    ? name[(dot + 1)..].ToLowerInvariant()
                    : string.Empty;
            }
        }

        public string FileBadgeText
        {
            get
            {
                string extension = FileExtension;
                return extension.Length == 0
                    ? "FILE"
                    : extension[..Math.Min(4, extension.Length)].ToUpperInvariant();
            }
        }

        public Brush FileBadgeBrush
            => FileBadgeBrushes.TryGetValue(FileExtension, out SolidColorBrush? brush)
                ? brush
                : _owner.AccentBrush;

        public bool IsVoice => Model.IsVoice;
        public string VoiceText
        {
            get
            {
                VoicePayload? voice = Model.ParseVoice();
                return voice is null ? "Voice message" : $"Voice note · {FormatDuration(voice.DurationSec)}";
            }
        }
        public string VoiceListenedText => _listened ? "✓" : string.Empty;
        public bool IsListened => _listened;

        public ObservableCollection<VoiceBarViewModel> VoiceBars => _voiceBars;
        public double VoiceFallbackDurationSec => _voiceFallbackDurationSec;
        public MaterialIconKind VoicePlayIconKind
        {
            get => _voicePlayIconKind;
            private set
            {
                if (SetProperty(ref _voicePlayIconKind, value))
                    OnPropertyChanged(nameof(VoiceButtonIconKind));
            }
        }

        /// <summary>While a voice/audio file is not downloaded (auto-download off),
        /// the play button offers the download instead.</summary>
        public MaterialIconKind VoiceButtonIconKind
            => (NeedsVoiceDownload || (IsAudioAttachment && NeedsDownload)) && !IsDownloading
                ? MaterialIconKind.Download
                : _voicePlayIconKind;
        public double VoiceProgressWidth
            => Math.Clamp(_voiceProgressRatio, 0, 1) * Math.Max(_voiceTrackWidth, 1);
        public string VoiceSpeedText
        {
            get => _voiceSpeedText;
            private set => SetProperty(ref _voiceSpeedText, value);
        }
        public string VoiceTimeText
        {
            get
            {
                if (NeedsVoiceDownload || (IsAudioAttachment && NeedsDownload)) return "Tap to download";
                if (IsDownloading) return string.Empty; // percent + ETA shown beside
                int total = (int)(_voiceDurationSec > 0 ? _voiceDurationSec : _voiceFallbackDurationSec);
                if (total <= 0)
                {
                    if (IsAudioAttachment && _media is { } audio)
                        return $"{FileExtension.ToUpperInvariant()} · {FormatSize(audio.SizeBytes)}";
                    return "Audio";
                }
                if (!_voiceActive || _voicePositionSec <= 0) return FormatDuration(total);
                string state = _voicePlaying ? "Playing" : "Paused";
                return $"{state} {FormatDuration((int)_voicePositionSec)} / {FormatDuration(total)}";
            }
        }

        public bool IsUploading => _isUploading
            || string.Equals(Model.Status, "uploading", StringComparison.OrdinalIgnoreCase);
        public double UploadProgressRatio => _uploadProgressRatio;
        public string UploadProgressText => $"{Math.Round(_uploadProgressRatio * 100)}%";

        public string StatusText
        {
            get
            {
                if (!IsMine) return string.Empty;
                return (Model.Status ?? string.Empty).ToLowerInvariant() switch
                {
                    "uploading" => "Uploading…",
                    "sending" => "Sending…",
                    "sent" => "Sent",
                    "read" => "Read",
                    _ => string.Empty
                };
            }
        }

        public string EditedText => Model.EditedAt is null ? string.Empty : "edited";
        public string PinnedPreview => Shorten(_owner.MessageDisplayText(Model), 80);
        public bool CanEdit => IsMine && !Model.IsVoice && !Model.IsCall && _poll is null;
        public bool CanPin => !Model.Id.StartsWith("local:", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(Model.PinScope);
        public bool IsPinned => !string.IsNullOrWhiteSpace(Model.PinScope);
        public bool CanDelete => !Model.Id.StartsWith("local:", StringComparison.Ordinal);
        public bool CanDeleteForEveryone => IsMine || _owner._allowDeleteOthers;
        public bool HasPinnedPin => !string.IsNullOrWhiteSpace(Model.PinScope);

        public void SetSenderAvatar(Bitmap bitmap)
        {
            _senderAvatar = bitmap;
            OnPropertyChanged(nameof(SenderAvatar));
            OnPropertyChanged(nameof(HasSenderAvatar));
        }

        public void SetThumbnail(Bitmap bitmap)
        {
            _thumbnail = bitmap;
            OnPropertyChanged(nameof(Thumbnail));
            OnPropertyChanged(nameof(HasThumbnail));
            OnPropertyChanged(nameof(HasNoThumbnail));
            OnPropertyChanged(nameof(IsMediaLoading));
            OnPropertyChanged(nameof(IsMediaSpinnerActive));
            OnPropertyChanged(nameof(IsThumbLoading));
            OnPropertyChanged(nameof(IsMediaLoadFailed));
            OnPropertyChanged(nameof(IsMediaDownloaded));
            OnPropertyChanged(nameof(IsMediaDownloadPending));
            OnPropertyChanged(nameof(NeedsDownload));
            UpdateMediaCardSize();
        }

        public void SetUploadProgress(double ratio)
        {
            _isUploading = true;
            _uploadProgressRatio = Math.Clamp(ratio, 0, 1);
            UpdateTransferEta(_uploadProgressRatio);
            OnPropertyChanged(nameof(IsUploading));
            OnPropertyChanged(nameof(InlinePreviewsEnabled));
            OnPropertyChanged(nameof(IsMediaSpinnerActive));
            OnPropertyChanged(nameof(IsThumbLoading));
            OnPropertyChanged(nameof(IsMediaTransferActive));
            OnPropertyChanged(nameof(UploadProgressRatio));
            OnPropertyChanged(nameof(UploadProgressText));
            OnPropertyChanged(nameof(TransferPercentText));
            OnPropertyChanged(nameof(TransferStatusText));
        }

        public void SeekVoiceFromRatio(double ratio) => _owner.SeekVoice(this, ratio);

        public void SetVoiceTrackWidth(double width)
        {
            if (Math.Abs(width - _voiceTrackWidth) < 0.5) return;
            _voiceTrackWidth = width;
            OnPropertyChanged(nameof(VoiceProgressWidth));
        }

        public void SetVoiceProgress(double position, double total)
        {
            _voicePositionSec = Math.Max(0, position);
            _voiceDurationSec = Math.Max(0, total);
            double ratio = _voiceDurationSec > 0
                ? Math.Clamp(_voicePositionSec / _voiceDurationSec, 0, 1)
                : 0;
            if (Math.Abs(ratio - _voiceProgressRatio) >= 0.002)
            {
                _voiceProgressRatio = ratio;
                int played = (int)(ratio * _voiceBars.Count);
                for (int i = 0; i < _voiceBars.Count; i++)
                    _voiceBars[i].SetPlayed(i < played);
                OnPropertyChanged(nameof(VoiceProgressWidth));
            }
            OnPropertyChanged(nameof(VoiceTimeText));
        }

        public void SetVoiceActive(bool active)
        {
            if (_voiceActive == active) return;
            _voiceActive = active;
            OnPropertyChanged(nameof(VoiceTimeText));
        }

        public void SetVoicePlaying(bool playing)
        {
            _voicePlaying = playing;
            VoicePlayIconKind = playing ? MaterialIconKind.Pause : MaterialIconKind.Play;
            OnPropertyChanged(nameof(VoiceTimeText));
        }

        public void ResetVoicePlayback()
        {
            _voiceActive = false;
            _voicePlaying = false;
            _voicePositionSec = 0;
            _voiceDurationSec = 0;
            _voiceProgressRatio = 0;
            VoicePlayIconKind = MaterialIconKind.Play;
            foreach (VoiceBarViewModel bar in _voiceBars) bar.SetPlayed(false);
            OnPropertyChanged(nameof(VoiceProgressWidth));
            OnPropertyChanged(nameof(VoiceTimeText));
        }

        public void SetVoiceSpeedLabel(string label) => VoiceSpeedText = label;

        public void MarkListened()
        {
            _listened = true;
            OnPropertyChanged(nameof(VoiceListenedText));
            OnPropertyChanged(nameof(IsListened));
        }

        public void RefreshTheme()
        {
            foreach (VoiceBarViewModel bar in _voiceBars) bar.SetBrush(BubbleAccentBrush);
            OnPropertyChanged(nameof(BubbleBrush));
            OnPropertyChanged(nameof(BubbleForegroundBrush));
            OnPropertyChanged(nameof(BubbleMutedBrush));
            OnPropertyChanged(nameof(BubbleAccentBrush));
            OnPropertyChanged(nameof(BubbleBorderBrush));
            OnPropertyChanged(nameof(BubbleEmbedBrush));
            OnPropertyChanged(nameof(BubbleEmbedBorderBrush));
            OnPropertyChanged(nameof(FileBadgeBrush));
            OnPropertyChanged(nameof(CallAccentBrush));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged(string name)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        /// <summary> Lets the owner push property updates into message templates. </summary>
        public void OnPropertyChangedPublic(string name) => OnPropertyChanged(name);

        private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name!);
            return true;
        }
    }

    public sealed class VoiceBarViewModel : INotifyPropertyChanged
    {
        private double _opacity;
        private Brush _brush;

        public VoiceBarViewModel(double height, double opacity, Brush brush)
        {
            Height = height;
            _opacity = opacity;
            _brush = brush;
        }

        public double Height { get; }
        public double Opacity { get => _opacity; private set => SetProperty(ref _opacity, value); }
        public Brush Brush { get => _brush; private set => SetProperty(ref _brush, value); }

        public void SetPlayed(bool played) => Opacity = played ? 1.0 : 0.45;
        public void SetBrush(Brush brush) => Brush = brush;

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name!);
            return true;
        }
    }

    /// <summary>One poll option row: live votes, percent, voter names, my-vote mark.
    /// Updated in place when poll state arrives (render, vote, realtime).</summary>
    public sealed class PollOptionViewModel : INotifyPropertyChanged
    {
        private readonly string _pollId;
        private int _votes;
        private int _total;
        private string? _myVoteOptionId;
        private IReadOnlyList<string> _voters;

        public PollOptionViewModel(
            MessageViewModel target, PollOption option, int total, string? myVoteOptionId)
        {
            _pollId = target.PollId ?? string.Empty;
            OptionId = option.Id;
            Text = option.Text;
            _votes = option.Votes;
            _total = total;
            _myVoteOptionId = myVoteOptionId;
            _voters = option.Voters ?? Array.Empty<string>();
            VoteCommand = new RelayCommand(_ => target.VoteFor(option.Id));
        }

        public string OptionId { get; }
        public string Text { get; }
        public ICommand VoteCommand { get; }

        public bool IsMyVote => _myVoteOptionId == OptionId;
        public bool HasVotes => _total > 0;
        public double Percent => _total > 0 ? Math.Clamp(_votes * 100.0 / _total, 0, 100) : 0;
        public string PercentText => _total > 0 ? $"{Percent:F0}%" : string.Empty;
        public string VotesCountText => _total > 0 ? $"{_votes}" : string.Empty;
        public bool HasVoters => _voters.Count > 0;
        public string VotersText => string.Join(", ", _voters);

        public void Update(PollOption option, int total, string? myVoteOptionId)
        {
            _votes = option.Votes;
            _total = total;
            _myVoteOptionId = myVoteOptionId;
            _voters = option.Voters ?? Array.Empty<string>();
            OnPropertyChanged(nameof(IsMyVote));
            OnPropertyChanged(nameof(HasVotes));
            OnPropertyChanged(nameof(Percent));
            OnPropertyChanged(nameof(PercentText));
            OnPropertyChanged(nameof(VotesCountText));
            OnPropertyChanged(nameof(HasVoters));
            OnPropertyChanged(nameof(VotersText));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class EmojiItem
    {
        public EmojiItem(MainViewModel owner, string emoji, string name)
        {
            Char = emoji;
            Name = name;
            SelectCommand = new RelayCommand(_ => owner.SelectEmoji(emoji));
        }

        public string Char { get; }
        public string Name { get; }
        public ICommand SelectCommand { get; }
    }

    /// <summary>One category chip above the emoji grid.</summary>
    public sealed class EmojiCategoryChip : INotifyPropertyChanged
    {
        private bool _isSelected;

        public EmojiCategoryChip(MainViewModel owner, string name)
        {
            Name = name;
            SelectCommand = new RelayCommand(_ => owner.SelectedEmojiCategory = name);
        }

        public string Name { get; }
        public ICommand SelectCommand { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        private void SetProperty<T>(ref T field, T value)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed class ForwardTargetViewModel
    {
        public ForwardTargetViewModel(MainViewModel owner, ChatSummary chat)
        {
            Title = chat.Title;
            IsFavorites = chat.IsFavorites;
            // Reuse the loaded avatar/initial from the live chat row when available.
            ChatViewModel? vm = owner.Chats.FirstOrDefault(c => c.Model.Id == chat.Id);
            if (vm is not null)
            {
                Initial = vm.Initial;
                Avatar = vm.Avatar;
            }
            else
            {
                string trimmed = chat.Title.Trim();
                Initial = chat.IsFavorites ? "★" : (trimmed.Length == 0 ? "?" : char.ToUpperInvariant(trimmed[0]).ToString());
            }
            SelectCommand = new RelayCommand(_ => owner.ForwardToAsync(chat));
        }

        public string Title { get; }
        public string Initial { get; }
        public Bitmap? Avatar { get; }
        public bool IsFavorites { get; }
        public bool HasAvatar => Avatar is not null;
        public bool HasNoAvatar => Avatar is null;
        public ICommand SelectCommand { get; }
    }
}

/// <summary>One editable option row in the Telegram-style poll composer.</summary>
public sealed class PollOptionInput : INotifyPropertyChanged
{
    private string _text = string.Empty;
    public string Text { get => _text; set => SetProperty(ref _text, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetProperty<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
    }
}

internal sealed class RelayCommand : ICommand
{
    private readonly Action<object?>? _execute;
    private readonly Func<object?, Task>? _executeAsync;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public RelayCommand(Func<object?, Task> executeAsync, Func<object?, bool>? canExecute = null)
    {
        _executeAsync = executeAsync;
        _canExecute = canExecute;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter)
    {
        if (_execute is not null)
        {
            _execute(parameter);
            return;
        }
        _ = RunAsync(parameter);
    }

    private async Task RunAsync(object? parameter)
    {
        try
        {
            if (_executeAsync is not null) await _executeAsync(parameter);
        }
        catch (Exception ex)
        {
            AppLog.Error("Command failed: " + ex.Message);
        }
    }

    public event EventHandler? CanExecuteChanged;

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
