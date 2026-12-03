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
    private bool _globalSearch;
    private bool _isSearchFiltersVisible;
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
    private string _pollOptionsText = string.Empty;
    private string _composerContextTitle = string.Empty;
    private string _composerContextText = string.Empty;
    private bool _hasComposerContext;

    private string _selectedEmojiCategory = "Smileys";
    private string _cacheSizeText = "Cache: empty";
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
    private bool _isPermissionPromptVisible;
    private string _permissionTitle = "Microphone access";
    private string _permissionBody = string.Empty;
    private TaskCompletionSource<bool>? _permissionTcs;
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
    private CancellationTokenSource? _typingResetCts;

    public MainViewModel(MainWindow window, ApiClient api, UserProfile user)
    {
        _window = window;
        _api = api;
        _user = user;
        _settings = AppSettingsStore.Load();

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
        ScreenShareQualities = new[] { "HD", "FHD", "Native" };
        InitializeEmojis();

        SendCommand = new RelayCommand(_ => SendCurrentMessageAsync());
        AttachCommand = new RelayCommand(_ => AttachFileAsync());
        AttachVoiceCommand = new RelayCommand(_ => AttachVoiceAsync());
        CancelVoiceRecordingCommand = new RelayCommand(_ => CancelVoiceRecordingAsync());
        StopVoiceRecordingCommand = new RelayCommand(_ => StopAndSendVoiceAsync());
        CycleVoiceSpeedCommand = new RelayCommand(_ => CycleVoiceSpeed());
        ToggleEmojiCommand = new RelayCommand(_ => ToggleEmoji());
        TogglePollComposerCommand = new RelayCommand(_ => TogglePollComposer());
        CancelPollCommand = new RelayCommand(_ => CancelPoll());
        CreatePollCommand = new RelayCommand(_ => CreatePollAsync());
        ClearComposerCommand = new RelayCommand(_ => ClearComposer());
        ToggleThemeCommand = new RelayCommand(_ => ToggleTheme());
        ToggleConsoleCommand = new RelayCommand(_ => IsConsoleOpen = !IsConsoleOpen);
        CloseConsoleCommand = new RelayCommand(_ => IsConsoleOpen = false);
        ClearConsoleCommand = new RelayCommand(_ => { AppLog.Clear(); ConsoleLines.Clear(); });
        OpenSettingsCommand = new RelayCommand(_ => OpenSettings());
        CloseSettingsCommand = new RelayCommand(_ => IsSettingsOpen = false);
        CheckForUpdatesCommand = new RelayCommand(_ => RunUpdateCheckAsync());
        InstallUpdateCommand = new RelayCommand(_ => UpdateInstallButtonAsync());
        TogglePeerPanelCommand = new RelayCommand(_ => TogglePeerPanel());
        ClosePeerPanelCommand = new RelayCommand(_ => ClosePeerPanel());
        SelectMyChatsFilterCommand = new RelayCommand(_ => SetSearchFilter(false));
        SelectGlobalFilterCommand = new RelayCommand(_ => SetSearchFilter(true));
        StartChatWithFirstResultCommand = new RelayCommand(_ => StartChatWithFirstResult());
        OpenProfileCommand = new RelayCommand(_ => OpenProfile());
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
        AllowPermissionCommand = new RelayCommand(_ => CompletePermission(true));
        DenyPermissionCommand = new RelayCommand(_ => CompletePermission(false));
        OpenScreenPickerCommand = new RelayCommand(_ => OpenScreenPicker());
        CancelScreenPickerCommand = new RelayCommand(_ => CloseScreenPicker());
        ShareScreenCommand = new RelayCommand(_ => ShareSelectedScreenAsync());
        ToggleVolumePanelCommand = new RelayCommand(_ => IsVolumePanelVisible = !IsVolumePanelVisible);
        CloseVolumePanelCommand = new RelayCommand(_ => IsVolumePanelVisible = false);
        SetPeerCallVolumeCommand = new RelayCommand(p => SetPeerCallVolume(p));
        SignOutCommand = new RelayCommand(_ => SignOutAsync());
        ClearCacheCommand = new RelayCommand(_ => ClearCache());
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
        OpenMentionCommand = new RelayCommand(p => _ = OpenMentionProfileAsync(p as string));
        OpenLinkCommand = new RelayCommand(p => OpenExternalLink(p as string));
        MessageMenuViewCommand = new RelayCommand(p => SetMessageMenuView(p as string));
        MessageMenuPinCommand = new RelayCommand(p => MenuPinAsync(p as string));
        MessageMenuDeleteCommand = new RelayCommand(p => MenuDeleteAsync(string.Equals(p as string, "all", StringComparison.Ordinal)));
        SelectChatBackgroundCommand = new RelayCommand(p => { if (p is string id && ChatBackground != id) ChatBackground = id; });
        SyncBackgroundSelection();
        TestNotificationCommand = new RelayCommand(_ => TestNotification());
        NotificationService.Style = _settings.NotificationStyle;
        NotificationService.MaxVisible = Math.Clamp(_settings.MaxVisibleNotifications, 1, 5);

        _callDurationTimer.Tick += (_, _) => UpdateCallDuration();
        _chatBackgroundBlurTimer.Tick += (_, _) =>
        {
            _chatBackgroundBlurTimer.Stop();
            AppSettingsStore.Save(_settings);
            ReloadChatBackground();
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
        foreach (AppLog.Entry entry in AppLog.Snapshot())
            ConsoleLines.Add(entry.Line);
        _ = LoadMyAvatarAsync();
    }

    // ---------- Collections and commands ----------

    public ObservableCollection<ChatViewModel> Chats { get; } = new();
    public ObservableCollection<MessageViewModel> Messages { get; } = new();
    public ObservableCollection<MessageViewModel> PinnedMessages { get; } = new();
    public ObservableCollection<ForwardTargetViewModel> ForwardTargets { get; } = new();
    public ObservableCollection<string> ConsoleLines { get; } = new();
    public ObservableCollection<EmojiItem> Emojis { get; } = new();
    public ObservableCollection<string> EmojiCategories { get; } = new();
    public string EmojiSearch
    {
        get => _emojiSearch;
        set { if (SetProperty(ref _emojiSearch, value)) RefreshEmojis(); }
    }
    public ObservableCollection<ScreenShareItem> Monitors { get; } = new();
    public ObservableCollection<ScreenShareItem> Windows { get; } = new();

    public IReadOnlyList<string> ScreenCaptureModes { get; }
    public IReadOnlyList<string> ScreenShareQualities { get; }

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
    public ICommand AttachCommand { get; }
    public ICommand AttachVoiceCommand { get; }
    public ICommand CancelVoiceRecordingCommand { get; }
    public ICommand StopVoiceRecordingCommand { get; }
    public ICommand CycleVoiceSpeedCommand { get; }
    public ICommand ToggleEmojiCommand { get; }
    public ICommand TogglePollComposerCommand { get; }
    public ICommand CancelPollCommand { get; }
    public ICommand CreatePollCommand { get; }
    public ICommand ClearComposerCommand { get; }
    public ICommand ToggleThemeCommand { get; }
    public ICommand ToggleConsoleCommand { get; }
    public ICommand CloseConsoleCommand { get; }
    public ICommand ClearConsoleCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand CloseSettingsCommand { get; }
    public ICommand CheckForUpdatesCommand { get; }
    public ICommand InstallUpdateCommand { get; }
    public ICommand TogglePeerPanelCommand { get; }
    public ICommand ClosePeerPanelCommand { get; }
    public ICommand OpenProfileCommand { get; }
    public ICommand CloseProfileCommand { get; }
    public ICommand SaveProfileCommand { get; }
    public ICommand RemoveAvatarCommand { get; }
    public ICommand OpenFavoritesCommand { get; }
    public ICommand SelectMyChatsFilterCommand { get; }
    public ICommand SelectGlobalFilterCommand { get; }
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
    public ICommand AllowPermissionCommand { get; }
    public ICommand DenyPermissionCommand { get; }
    public ICommand OpenScreenPickerCommand { get; }
    public ICommand CancelScreenPickerCommand { get; }
    public ICommand ShareScreenCommand { get; }
    public ICommand ToggleVolumePanelCommand { get; }
    public ICommand CloseVolumePanelCommand { get; }
    public ICommand SetPeerCallVolumeCommand { get; }
    public ICommand SignOutCommand { get; }
    public ICommand ClearCacheCommand { get; }
    public ICommand UploadAvatarCommand { get; }
    public ICommand CloseMediaPreviewCommand { get; }
    public ICommand SaveMediaCommand { get; }
    public ICommand OpenMediaExternallyCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand TogglePlayCommand { get; }
    public ICommand SetVideoSpeedCommand { get; }
    public ICommand CycleSpeedCommand { get; }    public ICommand CancelForwardCommand { get; }
    public ICommand CloseMessageMenuCommand { get; }

    public ICommand TestNotificationCommand { get; }
    public ICommand OpenMentionCommand { get; }
    public ICommand OpenLinkCommand { get; }
    public ICommand MessageMenuViewCommand { get; }
    public ICommand MessageMenuPinCommand { get; }
    public ICommand MessageMenuDeleteCommand { get; }

    public UserProfile User => _user;

    // ---------- Simple state ----------

    public string ChatsTitle { get => _chatsTitle; set => SetProperty(ref _chatsTitle, value); }
    public string ThreadTitle { get => _threadTitle; set => SetProperty(ref _threadTitle, value); }
    public string ThreadStatus { get => _threadStatus; set => SetProperty(ref _threadStatus, value); }
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
    public string TypingText { get => _typingText; set => SetProperty(ref _typingText, value); }
    public string ThemeIcon { get => _themeIcon; set => SetProperty(ref _themeIcon, value); }
    public bool HasChat { get => _hasChat; set => SetProperty(ref _hasChat, value); }
    public bool ShowEmptyState { get => _showEmptyState; set => SetProperty(ref _showEmptyState, value); }
    public bool HasAnyChats => _allChats.Count > 0;
    public string EmptyStateTitle => HasAnyChats ? "Open a chat" : "No chats yet";
    public string EmptyStateText => HasAnyChats
        ? "Choose a conversation on the left or search for a friend to start one."
        : "Search for a friend above to start a conversation.";
    public bool HasPinned { get => _hasPinned; set => SetProperty(ref _hasPinned, value); }
    public bool HasFavorites { get => _hasFavorites; set => SetProperty(ref _hasFavorites, value); }
    public bool IsSearchFiltersVisible
    {
        get => _isSearchFiltersVisible;
        set => SetProperty(ref _isSearchFiltersVisible, value);
    }
    public bool IsMyChatsFilterSelected => !_globalSearch;
    public bool IsGlobalFilterSelected => _globalSearch;
    public double MyChatsFilterOpacity => _globalSearch ? 0.55 : 1;
    public double GlobalFilterOpacity => _globalSearch ? 1 : 0.55;
    public bool IsChatListVisible => !_globalSearch;
    public bool IsGlobalResultsVisible => _globalSearch && _searchResults.Count > 0;
    public bool IsPeerPanelVisible { get => _isPeerPanelVisible; set => SetProperty(ref _isPeerPanelVisible, value); }
    public bool IsProfileOpen { get => _isProfileOpen; set => SetProperty(ref _isProfileOpen, value); }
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
    public bool IsConnectionFailed { get => _isConnectionFailed; set => SetProperty(ref _isConnectionFailed, value); }
    public bool IsUploading { get => _isUploading; set => SetProperty(ref _isUploading, value); }
    public double UploadProgress { get => _uploadProgress; set => SetProperty(ref _uploadProgress, value); }
    public string PollQuestion { get => _pollQuestion; set => SetProperty(ref _pollQuestion, value); }
    public string PollOptionsText { get => _pollOptionsText; set => SetProperty(ref _pollOptionsText, value); }
    public string ComposerContextTitle { get => _composerContextTitle; set => SetProperty(ref _composerContextTitle, value); }
    public string ComposerContextText { get => _composerContextText; set => SetProperty(ref _composerContextText, value); }
    public bool HasComposerContext { get => _hasComposerContext; set => SetProperty(ref _hasComposerContext, value); }
    public bool IsRecordingVoice { get => _isRecordingVoice; set => SetProperty(ref _isRecordingVoice, value); }
    public string VoiceRecordingText { get => _voiceRecordingText; set => SetProperty(ref _voiceRecordingText, value); }
    public ObservableCollection<double> VoiceLevels => _voiceLevels;
    public string SelectedEmojiCategory { get => _selectedEmojiCategory; set { if (SetProperty(ref _selectedEmojiCategory, value)) RefreshEmojis(); } }
    public string CacheSizeText { get => _cacheSizeText; set => SetProperty(ref _cacheSizeText, value); }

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
    public bool IsScreenSharing { get => _isScreenSharing; set => SetProperty(ref _isScreenSharing, value); }
    public bool CallEngineReady { get => _callEngineReady; set => SetProperty(ref _callEngineReady, value); }
    public bool IsPermissionPromptVisible { get => _isPermissionPromptVisible; set => SetProperty(ref _isPermissionPromptVisible, value); }
    public string PermissionTitle { get => _permissionTitle; set => SetProperty(ref _permissionTitle, value); }
    public string PermissionBody { get => _permissionBody; set => SetProperty(ref _permissionBody, value); }
    public bool IsScreenPickerVisible { get => _isScreenPickerVisible; set => SetProperty(ref _isScreenPickerVisible, value); }
    public bool IsVolumePanelVisible { get => _isVolumePanelVisible; set => SetProperty(ref _isVolumePanelVisible, value); }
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
            int fps = Math.Clamp(value, 30, 60);
            if (_settings.ScreenShareFps == fps) return;
            _settings.ScreenShareFps = fps;
            if (_calls is not null) _calls.ScreenShareFps = fps;
            AppSettingsStore.Save(_settings);
            OnPropertyChanged();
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
        public ChatBackgroundOption(string id, string label, IBrush? preview)
        {
            Id = id;
            Label = label;
            Preview = preview;
        }

        public string Id { get; }
        public string Label { get; }
        public IBrush? Preview { get; }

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
        new ChatBackgroundOption("None", "None", null),
        new ChatBackgroundOption("black", "Black", LoadBackgroundBrush("black")),
        new ChatBackgroundOption("black-gradient", "Black gradient", LoadBackgroundBrush("black-gradient")),
        new ChatBackgroundOption("white", "White", LoadBackgroundBrush("white")),
        new ChatBackgroundOption("white-gradient", "White gradient", LoadBackgroundBrush("white-gradient")),
    };

    private IBrush? _chatBackgroundBrush;
    private bool _chatBackgroundLoaded;
    private readonly DispatcherTimer _chatBackgroundBlurTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };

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
        }
    }

    public bool HasChatBackground => !string.IsNullOrWhiteSpace(_settings.ChatBackground);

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
            AppSettingsStore.Save(_settings);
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
            if (string.IsNullOrWhiteSpace(name)) return null;
            _chatBackgroundBrush = LoadBackgroundBrush(name, _settings.ChatBackgroundBlurAmount, fill: true);
            return _chatBackgroundBrush;
        }
    }

    public bool RaiseOnIncomingCall
    {
        get => _settings.RaiseWindowOnIncomingCall;
        set { _settings.RaiseWindowOnIncomingCall = value; AppSettingsStore.Save(_settings); OnPropertyChanged(); }
    }

    public bool ShowMessageNotifications
    {
        get => _settings.ShowMessageNotifications;
        set { _settings.ShowMessageNotifications = value; AppSettingsStore.Save(_settings); OnPropertyChanged(); }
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
        set { _settings.HideMessageTextInNotifications = value; AppSettingsStore.Save(_settings); OnPropertyChanged(); }
    }

    public bool ExperimentalTyping
    {
        get => _settings.ExperimentalTyping;
        set { _settings.ExperimentalTyping = value; AppSettingsStore.Save(_settings); OnPropertyChanged(); }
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
        }
    }

    public string ChatSearch
    {
        get => _chatSearch;
        set
        {
            if (!SetProperty(ref _chatSearch, value)) return;
            IsSearchFiltersVisible = !string.IsNullOrWhiteSpace(value) || _globalSearch;
            if (_globalSearch)
            {
                _ = SearchUsersAsync(value);
                return;
            }

            _userSearchCts?.Cancel();
            _searchResults.Clear();
            OnPropertyChanged(nameof(IsUserSearchVisible));
            OnPropertyChanged(nameof(IsGlobalResultsVisible));
            ApplyChatFilter();
        }
    }

    public ObservableCollection<UserSearchResultViewModel> SearchResults => _searchResults;

    public bool IsUserSearchVisible => _globalSearch && _searchResults.Count > 0;

    public string DraftText
    {
        get => _draftText;
        set
        {
            if (!SetProperty(ref _draftText, value)) return;
            OnPropertyChanged(nameof(CanSend));
            if (!string.IsNullOrWhiteSpace(value)) _ = NotifyTypingAsync();
        }
    }

    public bool CanSend => !_sendingMessage && SelectedChat is not null && !string.IsNullOrWhiteSpace(DraftText);

    public ChatViewModel? SelectedChat
    {
        get => _selectedChat;
        set
        {
            if (SetProperty(ref _selectedChat, value))
            {
                CloseMessageMenu();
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
        _calls.ScreenShareFps = Math.Clamp(_settings.ScreenShareFps, 30, 60);
        _calls.ScreenCaptureMode = NormalizeCaptureMode(_settings.ScreenCaptureMode);
        _calls.ScreenShareQuality = NormalizeQuality(_settings.ScreenShareQuality);

        _calls.Incoming += OnCallIncoming;
        _calls.StateChanged += OnCallStateChanged;
        _calls.SpeakingChanged += OnCallSpeakingChanged;
        _calls.StatsUpdated += OnCallStatsUpdated;
        _calls.ScreenShareStateChanged += OnCallScreenShareStateChanged;
        _calls.PeerMediaStateChanged += OnCallPeerMediaStateChanged;
        _calls.Busy += OnCallBusy;
    }

    public async Task InitializeAsync()
    {
        UpdateCacheSizeText();
        ApplyActiveServer();

        // The call WebView is created on demand. This keeps the main window light
        // instead of starting two native WebView children on every launch.
        try
        {
            await _calls!.InitializeAsync();
        }
        catch (Exception ex)
        {
            CallEngineReady = false;
            StatusText = "Call engine unavailable: " + ex.Message;
        }

        try
        {
            ClientConfig config = await _api.GetClientConfigAsync();
            _allowDeleteOthers = config.AllowDeleteOthersMessages;
        }
        catch
        {
            _allowDeleteOthers = true;
        }

        _ = LoadLimitsFromServerAsync();
        try
        {
            await RefreshChatsAsync(selectFirst: false);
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
            await LoadMessagesAsync();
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

    public void ShowSearchFilters() => IsSearchFiltersVisible = true;

    private void SetSearchFilter(bool global)
    {
        IsSearchFiltersVisible = true;
        if (_globalSearch == global)
        {
            if (global && !string.IsNullOrWhiteSpace(ChatSearch))
                _ = SearchUsersAsync(ChatSearch);
            return;
        }

        _globalSearch = global;
        OnPropertyChanged(nameof(IsMyChatsFilterSelected));
        OnPropertyChanged(nameof(IsGlobalFilterSelected));
        OnPropertyChanged(nameof(MyChatsFilterOpacity));
        OnPropertyChanged(nameof(GlobalFilterOpacity));
        OnPropertyChanged(nameof(IsChatListVisible));
        OnPropertyChanged(nameof(IsGlobalResultsVisible));
        OnPropertyChanged(nameof(IsUserSearchVisible));

        _userSearchCts?.Cancel();
        _searchResults.Clear();
        OnPropertyChanged(nameof(IsUserSearchVisible));
        OnPropertyChanged(nameof(IsGlobalResultsVisible));

        if (global)
        {
            if (!string.IsNullOrWhiteSpace(ChatSearch))
                _ = SearchUsersAsync(ChatSearch);
        }
        else
        {
            ApplyChatFilter();
        }
    }

    private void StartChatWithFirstResult()
    {
        if (!_globalSearch || _searchResults.Count == 0) return;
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
            OnPropertyChanged(nameof(IsUserSearchVisible));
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
            OnPropertyChanged(nameof(IsUserSearchVisible));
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
            SetSearchFilter(false);
            ChatSearch = string.Empty;
            _searchResults.Clear();
            OnPropertyChanged(nameof(IsUserSearchVisible));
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

        if (selectedId is not null)
        {
            ChatViewModel? restored = Chats.FirstOrDefault(c => c.Model.Id == selectedId);
            if (restored is not null && !ReferenceEquals(SelectedChat, restored))
                SelectedChat = restored;
            else if (restored is null)
                SelectedChat = null;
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

    private async Task LoadMessagesAsync(string? chatId = null)
    {
        chatId ??= SelectedChat?.Model.Id;
        if (chatId is null) return;

        MessageListResponse response = await _api.GetMessagesAsync(chatId);
        if (SelectedChat?.Model.Id != chatId) return;

        PrunePendingDuplicates(response.Items);
        _messages = response.Items;
        await RefreshPinnedAsync(chatId);
        RenderMessages();

        string signature = BuildMessageSignature(response.Items);
        string readSignature = chatId + ":" + signature;
        if (_readSignature != readSignature)
        {
            await _api.MarkReadAsync(chatId);
            _readSignature = readSignature;
            if (SelectedChat is not null)
            {
                SelectedChat.ClearUnread();
                _unreadCounts.Remove(chatId);
            }
        }
    }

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

        Messages.Clear();
        for (int i = 0; i < ordered.Count; i++)
        {
            ChatMessage message = ordered[i];
            bool previousInGroup = i > 0 && !separators[i] && IsSameGroup(ordered[i - 1], message);
            bool nextInGroup = i + 1 < ordered.Count
                               && !separators[i + 1]
                               && IsSameGroup(message, ordered[i + 1]);
            var vm = new MessageViewModel(this, message)
            {
                ShowDaySeparator = separators[i],
                DaySeparator = FormatDaySeparator(days[i]),
                IsGroupStart = previousInGroup,
                IsGroupEnd = !nextInGroup
            };
            Messages.Add(vm);
            if (message.IsVoice && _listenedVoices.Contains(message.Id))
                vm.MarkListened();
            string? senderAvatar = DisplayAvatar(message.Sender.AvatarDisplayUrl, message.Sender.AvatarUrl);
            if (!string.IsNullOrWhiteSpace(senderAvatar))
                _ = LoadSenderAvatarAsync(vm, ResolveMediaUrl(senderAvatar));
            if (!message.IsVoice && message.ParseMedia() is MediaPayload media && IsMediaKind(media.Kind))
            {
                _ = LoadMessageThumbnailAsync(vm, ResolveMediaUrl(media.Url), video: vm.IsVideo);
                if (vm.IsVideo) _ = LoadInlineVideoAsync(vm, ResolveMediaUrl(media.Url), media.FileName);
            }
            RequestLinkPreview(vm);
        }
        // Applied after layout, otherwise ScrollToEnd clamps against the old Extent.
        if (wasNearEnd) _window.ScrollToMessagesEnd();
        else _window.RestoreMessagesOffset(previousOffset);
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
            string local = _images.TryGetCachedFilePath(url, fileName)
                ?? await _images.DownloadToFileAsync(url, fileName).ConfigureAwait(true);
            await Dispatcher.UIThread.InvokeAsync(() => target.InlineVideoUrl = local);
        }
        catch
        {
            // The inline player stays on its poster fallback.
        }
    }

    private async Task LoadMessageThumbnailAsync(MessageViewModel target, string url, bool video = false)
    {
        try
        {
            Bitmap? bitmap = video
                ? await _window.GetVideoPosterAsync(url)
                : await LoadBitmapFromUrlAsync(url, 640);
            if (bitmap is not null)
            {
                target.SetThumbnail(bitmap);
                _window.ScrollToMessagesEndIfNear();
            }
        }
        catch
        {
            // Placeholder stays visible.
        }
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
            : chat.PeerTyping ? "typing…" : chat.PeerOnline ? "online" : PresenceText(chat.PeerLastSeenAt);

        PeerInitial = chat.IsFavorites ? string.Empty : InitialFor(chat.Title);
        PeerName = chat.Title;
        PeerHandle = string.IsNullOrWhiteSpace(chat.Username) ? string.Empty : "@" + chat.Username;
        PeerBio = chat.IsFavorites
            ? "This is your Favorites. Save messages, links and photos here so you can find them later. Only you can see this chat."
            : string.Empty;
        PeerPresence = chat.PeerTyping ? "typing…" : PresenceText(chat.PeerLastSeenAt);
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
        string text = DraftText.Trim();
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
        RenderMessages();

        _sendingMessage = true;
        UpdateCanSend();
        StatusText = "Sending…";
        try
        {
            ChatMessage sent = await _api.SendMessageAsync(chatId, text, reply?.Id);
            _pendingMessages.Remove(pending);
            // Upsert only this message. Reloading the whole conversation made the
            // list jump after every send, especially when it was already at the end.
            UpsertMessage(sent);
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
            RenderMessages();
        }
        finally
        {
            _sendingMessage = false;
            UpdateCanSend();
        }
    }

    private void UpdateCanSend() => OnPropertyChanged(nameof(CanSend));

    private async Task NotifyTypingAsync()
    {
        string? chatId = SelectedChat?.Model.Id;
        if (chatId is null || !_settings.ExperimentalTyping) return;
        _typingResetCts?.Cancel();
        _typingResetCts = new CancellationTokenSource();
        CancellationToken token = _typingResetCts.Token;
        try
        {
            await _api.SendTypingAsync(chatId);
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
        IsEmojiOpen = !IsEmojiOpen;
        if (IsEmojiOpen) IsPollComposerOpen = false;
    }

    private void TogglePollComposer()
    {
        IsPollComposerOpen = !IsPollComposerOpen;
        if (IsPollComposerOpen) IsEmojiOpen = false;
    }

    private void CancelPoll()
    {
        IsPollComposerOpen = false;
        PollQuestion = string.Empty;
        PollOptionsText = string.Empty;
    }

    private async Task CreatePollAsync()
    {
        string question = PollQuestion.Trim();
        List<string> options = PollOptionsText
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(o => o.Trim()).Where(o => o.Length > 0).Take(10).ToList();
        if (question.Length == 0 || options.Count < 2)
        {
            StatusText = "A poll needs a question and at least two options.";
            return;
        }
        if (SelectedChat is null) return;

        try
        {
            await _api.CreatePollAsync(SelectedChat.Model.Id, question, options);
            CancelPoll();
            await LoadMessagesAsync(SelectedChat.Model.Id);
            StatusText = "Poll created.";
        }
        catch (Exception ex)
        {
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
        string? path = await _window.PickFileAsync(audioOnly: false);
        if (path is null) return;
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
            await _api.SendVoiceAsync(SelectedChat.Model.Id, bytes, "voice" + ext, mime, 0, _replyingTo?.Id);
            ClearComposer();
            await LoadMessagesAsync(SelectedChat.Model.Id);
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
            await new MediaUploadService(_api).UploadAsync(
                chatId, path, kind, _settings.MaxFileBytes, progress);
            _pendingMessages.Remove(pending);
            ClearComposer();
            await LoadMessagesAsync(chatId);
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
        VoicePayload? voice = target.Model.ParseVoice();
        if (voice is null)
        {
            StatusText = "Voice message is unavailable.";
            return;
        }

        string url = ResolveMediaUrl(voice.Url);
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
            byte[] bytes = await _voiceCache.GetAsync(url);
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

        _activeMedia = media;
        _activeMediaUrl = ResolveMediaUrl(media.Url);
        PreviewCaption = media.FileName + " · " + FormatSize(media.SizeBytes);
        PreviewBitmap = null;
        _previewLoadFailed = false;
        OnPropertyChanged(nameof(PreviewIsFallback));
        bool video = target.IsVideo;
        PreviewIsVideo = video;
        PreviewIsImage = !video;
        IsMediaPreviewOpen = true;

        try
        {
            // Play and decode from a local cached file. Remote URLs can be CORS-blocked
            // inside the WebView and file:// URLs cannot be fetched by HttpClient.
            string localPath = await EnsureActiveMediaFileAsync();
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
            OnPropertyChanged(nameof(PreviewIsFallback));
            if (bitmap is null) StatusText = "Preview could not decode this image.";
        }
        catch (Exception ex)
        {
            _previewLoadFailed = true;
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
        _videoPlayer.PlayStateChanged += isPlaying => PreviewIsPlaying = isPlaying;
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
        _ = target;
        if (SelectedChat is null) return;
        try
        {
            await _api.VotePollAsync(SelectedChat.Model.Id, pollId, optionId);
            await LoadMessagesAsync(SelectedChat.Model.Id);
            StatusText = "Vote recorded.";
        }
        catch (Exception ex)
        {
            StatusText = "Vote failed: " + ex.Message;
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
            ? "Remove shared pin"
            : "Remove my pin";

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
                foreach (ChatViewModel chat in Chats)
                {
                    if (!string.Equals(chat.Model.PeerUserId, userId, StringComparison.Ordinal)) continue;
                    chat.Update(chat.Model with { PeerOnline = online });
                    if (SelectedChat?.Model.Id == chat.Model.Id)
                        PeerPresence = online ? "online" : "offline";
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
                                else if (_settings.ShowMessageNotifications
                                    && !string.IsNullOrWhiteSpace(eventChatId))
                                {
                                    // Message elsewhere: notify sound together with a toast.
                                    IncrementUnread(eventChatId);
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
                    QueueRealtimeRefresh(chats: true, messages: eventChatId == SelectedChat?.Model.Id);
                    break;
                case "poll.updated":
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
                if (messages) await LoadMessagesAsync();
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
                ChatsTitle = "Chats · connected";
                IsConnectionFailed = false;
                if (_realtimeWasDisconnected)
                {
                    _realtimeWasDisconnected = false;
                    _ = OnRealtimeReconnectedAsync();
                }
                break;
            case RealtimeStatus.Reconnecting:
                ChatsTitle = "Chats · reconnecting";
                _realtimeWasDisconnected = true;
                break;
            case RealtimeStatus.Failed:
                ChatsTitle = "Chats · error";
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
        string peerName = SelectedChat?.Model.Title ?? "GoPing user";
        switch (type)
        {
            case "call.invite":
                await _calls.HandleInviteAsync(
                    callId,
                    ReadString(root, "chatId") ?? string.Empty,
                    ReadString(root, "fromUserId") ?? string.Empty,
                    peerName);
                break;
            case "call.accepted":
                await _calls.HandleAcceptedAsync(callId);
                break;
            case "call.rejected":
                await _calls.HandleRejectedAsync(callId);
                break;
            case "call.ended":
                await _calls.HandleEndedAsync(callId);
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

    private Task<bool> RequestPermissionAsync(string title, string body)
    {
        _permissionTcs?.TrySetResult(false);
        _permissionTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        PermissionTitle = title;
        PermissionBody = body;
        IsPermissionPromptVisible = true;
        return _permissionTcs.Task;
    }

    private void CompletePermission(bool allowed)
    {
        IsPermissionPromptVisible = false;
        _permissionTcs?.TrySetResult(allowed);
        _permissionTcs = null;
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
                IsVolumePanelVisible = false;
                CallPeerAvatar = null;
                if (IsCallVideoVisible) SetCallVideoVisible(false);
                CloseScreenPicker();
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
        CallStatus = local ? "You are speaking" : remote ? "Peer is speaking" : "Connected";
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
        CallStatus = active ? "Sharing " + (source ?? "screen") : "Screen sharing stopped";
    }

    private void OnCallPeerMediaStateChanged(bool peerMuted, bool peerDeafened)
    {
        if (peerMuted) CallStatus = "Peer microphone muted";
        else if (peerDeafened) CallStatus = "Peer audio deafened";
        else CallStatus = "Peer microphone on";
    }

    private void OnCallBusy(string message)
    {
        StatusText = message;
        CallStatus = message;
    }

    private void UpdateCallDuration()
    {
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

    private void SetPeerCallVolume(object? parameter)
    {
        if (parameter is null) return;
        if (parameter is double d) PeerCallVolume = d;
        else if (double.TryParse(parameter.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            PeerCallVolume = value;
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
        if (_window is not null)
            _window.SetPeerPanelWidth(300);
    }

    private void ClosePeerPanel()
    {
        IsPeerPanelVisible = false;
        if (_window is not null)
            _window.SetPeerPanelWidth(0);
    }

    // ---------- Own profile (same layout as the original WPF client) ----------

    private void OpenProfile()
    {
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
        long bytes = CacheService.EstimateSize();
        CacheSizeText = bytes > 0
            ? $"Local cache: {bytes / (1024.0 * 1024.0):F1} MB"
            : "Local cache: empty";
    }

    private void ClearCache()
    {
        long before = CacheService.EstimateSize();
        CacheService.Clear();
        CacheSizeText = before > 0
            ? $"About {before / (1024.0 * 1024.0):F1} MB will be removed on restart."
            : "Cache is already empty.";
        AppLog.Info("Cache cleanup scheduled.");
    }

    // ---------- Updates (restored from the original WPF desktop client) ----------

    private void OpenSettings()
    {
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
            EmojiCategories.Add(category.Name);
        if (EmojiCategories.Count > 0)
            _selectedEmojiCategory = EmojiCategories[0];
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
        OnPropertyChanged(nameof(SelectedEmojiCategory));
    }

    private void SelectEmoji(string emoji)
    {
        DraftText += emoji;
        IsEmojiOpen = false;
        _window.FocusMessageBox();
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

    private static string PresenceText(DateTimeOffset? lastSeenAt)
    {
        if (lastSeenAt is null) return "last seen recently";
        TimeSpan delta = DateTimeOffset.UtcNow - lastSeenAt.Value;
        if (delta < TimeSpan.FromMinutes(5)) return "last seen just now";
        if (delta < TimeSpan.FromHours(1)) return $"last seen {(int)delta.TotalMinutes}m ago";
        if (delta < TimeSpan.FromHours(24)) return $"last seen {(int)delta.TotalHours}h ago";
        return "last seen " + lastSeenAt.Value.LocalDateTime.ToString("d MMM", CultureInfo.InvariantCulture);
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
        => string.Equals(quality, "FHD", StringComparison.OrdinalIgnoreCase)
           || string.Equals(quality, "Native", StringComparison.OrdinalIgnoreCase)
            ? quality!.ToUpperInvariant() : "HD";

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
        }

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
        public bool IsTyping => _typing;
        public bool HasUnread => _unread > 0;
        public string UnreadText => _unread > 99 ? "99+" : _unread.ToString(CultureInfo.InvariantCulture);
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
            OnPropertyChanged(nameof(IsTyping));
            OnPropertyChanged(nameof(HasUnread));
            OnPropertyChanged(nameof(UnreadText));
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

            if (model.IsVoice)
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
            CycleVoiceSpeedCommand = new RelayCommand(_ => owner.CycleVoiceSpeed());
            ShowPinnedCommand = new RelayCommand(_ => owner.ScrollToMessage(model.Id));

            PollOptions = new ObservableCollection<PollOptionViewModel>();
            if (_poll is not null)
            {
                int total = _poll.PollOptions.Sum(o => o.Votes);
                foreach (PollOption option in _poll.PollOptions)
                    PollOptions.Add(new PollOptionViewModel(owner, this, _poll.PollId, option, total));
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
        public Brush BubbleBorderBrush => !string.IsNullOrWhiteSpace(Model.PinScope)
            ? _owner.AccentBrush
            : IsMine ? _owner.PrimaryBrush : _owner.BorderAccentBrush;
        public Brush BubbleEmbedBrush => IsMine ? _owner.EmbedMineBrush : _owner.EmbedOtherBrush;
        public Brush BubbleEmbedBorderBrush => IsMine ? _owner.EmbedBorderMineBrush : _owner.EmbedBorderOtherBrush;

        /// <summary>Inline previews pause while the full player overlay is open.</summary>
        public bool InlinePreviewsEnabled => !_owner.IsMediaPreviewOpen;
        public string TimeText => Model.CreatedAt.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        public string SenderLine => IsMine ? "You" : string.IsNullOrWhiteSpace(Model.Sender.Nickname) ? Model.Sender.Username : Model.Sender.Nickname;
        public string SenderName => string.IsNullOrWhiteSpace(Model.Sender.Nickname) ? Model.Sender.Username : Model.Sender.Nickname;
        public string SenderInitial => InitialFor(SenderName);
        public Bitmap? SenderAvatar => _senderAvatar;
        public bool HasSenderAvatar => _senderAvatar is not null;
        public bool ShowSenderLine => false;
        public bool ShowPeerAvatar => IsNotMine && !IsCall;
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
        public string PollFooter
        {
            get
            {
                if (_poll is null) return string.Empty;
                int total = _poll.PollOptions.Sum(o => o.Votes);
                return total == 0 ? "No votes yet" : $"{total} vote{(total == 1 ? string.Empty : "s")}";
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
        public string MediaFileName => _media?.FileName ?? string.Empty;
        public string MediaMeta => _media is null ? string.Empty : $"{_media.Kind} · {FormatSize(_media.SizeBytes)}";
        public Bitmap? Thumbnail => _thumbnail;
        public bool HasThumbnail => _thumbnail is not null;
        public bool HasNoThumbnail => _thumbnail is null;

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
            private set => SetProperty(ref _voicePlayIconKind, value);
        }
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
                int total = (int)(_voiceDurationSec > 0 ? _voiceDurationSec : _voiceFallbackDurationSec);
                if (total <= 0) return "Audio";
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
        public string PinText => string.IsNullOrWhiteSpace(Model.PinScope) ? string.Empty : "★";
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
        }

        public void SetUploadProgress(double ratio)
        {
            _isUploading = true;
            _uploadProgressRatio = Math.Clamp(ratio, 0, 1);
            OnPropertyChanged(nameof(IsUploading));
            OnPropertyChanged(nameof(UploadProgressRatio));
            OnPropertyChanged(nameof(UploadProgressText));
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

    public sealed class PollOptionViewModel
    {
        public PollOptionViewModel(MainViewModel owner, MessageViewModel target, string pollId, PollOption option, int total)
        {
            _ = target;
            string percent = total > 0 ? $" {(option.Votes * 100.0 / total):F0}%" : string.Empty;
            string votes = total > 0 ? $" ({option.Votes})" : string.Empty;
            Label = option.Text + votes + percent;
            VoteCommand = new RelayCommand(_ => owner.VotePollAsync(target, pollId, option.Id));
        }

        public string Label { get; }
        public ICommand VoteCommand { get; }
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

    public sealed class ForwardTargetViewModel
    {
        public ForwardTargetViewModel(MainViewModel owner, ChatSummary chat)
        {
            Title = chat.Title;
            SelectCommand = new RelayCommand(_ => owner.ForwardToAsync(chat));
        }

        public string Title { get; }
        public ICommand SelectCommand { get; }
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
