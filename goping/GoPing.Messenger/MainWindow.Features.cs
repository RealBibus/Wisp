using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GoPing.Models;
using GoPing.Services;

namespace GoPing;

public partial class MainWindow
{
    private readonly Dictionary<string, int> _unreadCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _listenedVoices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, VoiceAudioVisual> _voiceVisuals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _voiceListenedGlyphs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BitmapImage> _avatarBitmaps = new(StringComparer.OrdinalIgnoreCase);
    private readonly MediaImageService _mediaImages = new();
    private readonly VoiceAudioCache _voiceCache = new();
    private readonly DispatcherTimer _typingTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private string? _typingChatId;
    private MediaPayload? _activeMedia;
    private string? _activeMediaPath;
    private string? _activeMediaSavedPath;
    private readonly DispatcherTimer _mediaPositionTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _mediaPlaying;
    private bool _mediaSeeking;
    private string _separatorKey = string.Empty;
    private string? _activeVoiceMessageId;
    private bool _voicePlaying;
    private bool _voiceSeeking;
    private bool _voiceStartPending;
    private double _voicePositionSec;
    private double _voiceDurationSec;

    private sealed class VoiceAudioVisual
    {
        public string MessageId { get; init; } = "";
        public StackPanel Bars { get; init; } = new();
        public Grid Track { get; init; } = new();
        public Border Fill { get; init; } = new();
        public TextBlock Time { get; set; } = new();
        public double FallbackDuration { get; init; }
        public double LastRatio { get; set; } = -1;
    }

    // Аватары показываются в 26–40 px: кэшируем уменьшенную копию и не
    // загружаем исходное изображение заново при каждом обновлении чата.
    private async Task<BitmapImage?> LoadAvatarBitmapAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (_avatarBitmaps.TryGetValue(url, out BitmapImage? cached)) return cached;

        byte[] bytes = await _api.DownloadAvatarAsync(url);
        if (bytes.Length == 0) return null;

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.StreamSource = new MemoryStream(bytes, writable: false);
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = 80;
        bitmap.EndInit();
        bitmap.Freeze();

        if (_avatarBitmaps.Count > 120) _avatarBitmaps.Clear();
        _avatarBitmaps[url] = bitmap;
        return bitmap;
    }

    private void InitializeFeatures()
    {
        CacheService.InMemoryCleanup = () =>
        {
            EmojiCatalog.ClearCache();
            _messageRows.Clear();
            _unreadCounts.Clear();
            _mediaImages.Clear();
            _voiceCache.Clear();
            _voiceVisuals.Clear();
            _voiceListenedGlyphs.Clear();
            _avatarBitmaps.Clear();
            AppLog.Info("In-memory caches cleared.");
        };

        if (MessageBox is not null)
            MessageBox.TextChanged += (_, _) => NotifyTyping();

        if (TypingExperimentalCheckBox is not null)
            TypingExperimentalCheckBox.Checked += FeatureSettingsToggle_Changed;
        if (TypingExperimentalCheckBox is not null)
            TypingExperimentalCheckBox.Unchecked += FeatureSettingsToggle_Changed;
        if (NativeNotificationsCheckBox is not null)
            NativeNotificationsCheckBox.Checked += FeatureSettingsToggle_Changed;
        if (NativeNotificationsCheckBox is not null)
            NativeNotificationsCheckBox.Unchecked += FeatureSettingsToggle_Changed;
        if (PollCreateButton is not null) PollCreateButton.Click += PollCreateButton_Click;
        if (PollCancelButton is not null) PollCancelButton.Click += PollCancelButton_Click;
        if (AddServerButton is not null) AddServerButton.Click += AddServerButton_Click;
        if (RemoveServerButton is not null) RemoveServerButton.Click += RemoveServerButton_Click;
        if (ResetServersButton is not null) ResetServersButton.Click += ResetServersButton_Click;
        if (ServersListBox is not null) ServersListBox.SelectionChanged += ServersListBox_SelectionChanged;
        if (SaveLimitsButton is not null) SaveLimitsButton.Click += SaveLimitsButton_Click;
        if (ClearCacheButton is not null) ClearCacheButton.Click += ClearCacheButton_Click;
        if (OpenAdminPanelButton is not null) OpenAdminPanelButton.Click += OpenAdminPanelButton_Click;
        if (AdminCloseButton is not null) AdminCloseButton.Click += AdminCloseButton_Click;
        if (AdminLoadLogsButton is not null) AdminLoadLogsButton.Click += AdminLoadLogsButton_Click;
        if (AdminIssueTokenButton is not null) AdminIssueTokenButton.Click += AdminIssueTokenButton_Click;

        _typingTimer.Tick += (_, _) =>
        {
            _typingTimer.Stop();
            _typingChatId = null;
        };

        ApplyFeatureSettingsToUi();
        ApplyActiveServer();
        UpdateCacheSizeText();
        _ = LoadLimitsFromServerAsync();
    }

    internal static bool IsMediaKind(string? kind)
        => string.Equals(kind, "photo", StringComparison.OrdinalIgnoreCase)
        || string.Equals(kind, "video", StringComparison.OrdinalIgnoreCase)
        || string.Equals(kind, "file", StringComparison.OrdinalIgnoreCase);

    internal static string FormatDaySeparator(DateTime day)
    {
        int days = (DateTime.Today - day.Date).Days;
        if (days <= 0) return "Today";
        if (days == 1) return "Yesterday";
        if (days < 7) return day.ToString("dddd");
        if (days < 14) return "A week ago";
        if (days < 21) return "Two weeks ago";
        return day.ToString("d MMMM yyyy");
    }

    private void ShowCompletionNotice()
    {
        UpdateCompletionNotice? notice = UpdateService.ConsumeCompletionNotice();
        if (notice is null) return;
        AppLog.Info("Update " + notice.Version + " applied successfully.");
        NotificationService.ShowUpdateApplied(notice);
    }

    private void ApplyFeatureSettingsToUi()
    {
        _suppressSettingsSave = true;
        try
        {
            if (TypingExperimentalCheckBox is not null)
                TypingExperimentalCheckBox.IsChecked = _appSettings.ExperimentalTyping;
            if (NativeNotificationsCheckBox is not null)
                NativeNotificationsCheckBox.IsChecked = _appSettings.NativeNotifications;
            if (MaxTextLengthBox is not null) MaxTextLengthBox.Text = _appSettings.MaxTextLength.ToString();
            if (MaxVoiceSecondsBox is not null) MaxVoiceSecondsBox.Text = _appSettings.MaxVoiceSeconds.ToString();
            if (MaxCallMinutesBox is not null) MaxCallMinutesBox.Text = _appSettings.MaxCallMinutes.ToString();
            if (MaxFileBytesBox is not null) MaxFileBytesBox.Text = _appSettings.MaxFileBytes.ToString();
            RefreshServersUi();
        }
        finally
        {
            _suppressSettingsSave = false;
        }
    }

    private void FeatureSettingsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSettingsSave) return;
        if (TypingExperimentalCheckBox is not null)
            _appSettings.ExperimentalTyping = TypingExperimentalCheckBox.IsChecked == true;
        if (NativeNotificationsCheckBox is not null)
            _appSettings.NativeNotifications = NativeNotificationsCheckBox.IsChecked == true;
        AppSettingsStore.Save(_appSettings);
    }

    private void RefreshServersUi()
    {
        if (ServersListBox is null) return;
        ServersListBox.ItemsSource = null;
        ServersListBox.ItemsSource = _appSettings.Servers.Select(s => $"{s.Name}  {s.Url}").ToList();
        if (!string.IsNullOrWhiteSpace(_appSettings.ActiveServerId))
        {
            var active = _appSettings.Servers.FirstOrDefault(s => s.Id == _appSettings.ActiveServerId);
            if (ActiveServerText is not null)
                ActiveServerText.Text = active is null ? "Active server: default" : $"Active server: {active.Name}";
        }
        else if (ActiveServerText is not null)
        {
            ActiveServerText.Text = "Active server: default. Add a friend's server to switch.";
        }
    }

    private void ApplyActiveServer()
    {
        var active = _appSettings.Servers.FirstOrDefault(s => s.Id == _appSettings.ActiveServerId);
        if (active is null || string.IsNullOrWhiteSpace(active.Url)) return;
        try
        {
            _api.SetBaseUrl(active.Url.Trim());
            AppLog.Info("Using server " + active.Name + " at " + active.Url);
            _realtime.Reconnect();
            _ = RefreshChatsAsync(selectFirst: false);
            _ = LoadLimitsFromServerAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Server address was rejected: " + ex.Message);
        }
    }

    private void AddServerButton_Click(object sender, RoutedEventArgs e)
    {
        string name = NewServerNameBox?.Text.Trim() ?? "";
        string url = NewServerUrlBox?.Text.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            if (LimitsHintText is not null) LimitsHintText.Text = "Enter a valid http or https server URL.";
            return;
        }
        if (string.IsNullOrWhiteSpace(name)) name = uri.Host;
        string id = Guid.NewGuid().ToString("N");
        var entry = new ServerEntry(id, name, url.TrimEnd('/'));
        _appSettings.Servers.Add(entry);
        _appSettings.ActiveServerId = id;
        AppSettingsStore.Save(_appSettings);
        if (NewServerNameBox is not null) NewServerNameBox.Text = "";
        if (NewServerUrlBox is not null) NewServerUrlBox.Text = "";
        RefreshServersUi();
        ApplyActiveServer();
        AppLog.Info("Server added: " + entry.Name);
    }

    private void RemoveServerButton_Click(object sender, RoutedEventArgs e)
    {
        if (ServersListBox?.SelectedIndex is not int index || index < 0 || index >= _appSettings.Servers.Count) return;
        string id = _appSettings.Servers[index].Id;
        _appSettings.Servers.RemoveAt(index);
        if (_appSettings.ActiveServerId == id) _appSettings.ActiveServerId = "";
        AppSettingsStore.Save(_appSettings);
        RefreshServersUi();
        ApplyActiveServer();
    }

    private void ResetServersButton_Click(object sender, RoutedEventArgs e)
    {
        _appSettings.Servers.Clear();
        _appSettings.ActiveServerId = "";
        AppSettingsStore.Save(_appSettings);
        RefreshServersUi();
        ApplyActiveServer();
        AppLog.Info("Server list reset.");
    }

    private void ServersListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSettingsSave || ServersListBox?.SelectedIndex is not int index) return;
        if (index < 0 || index >= _appSettings.Servers.Count) return;
        _appSettings.ActiveServerId = _appSettings.Servers[index].Id;
        AppSettingsStore.Save(_appSettings);
        RefreshServersUi();
        ApplyActiveServer();
    }

    private async Task LoadLimitsFromServerAsync()
    {
        try
        {
            LimitsConfig limits = await _api.GetLimitsAsync();
            _appSettings.MaxTextLength = limits.MaxTextLength;
            _appSettings.MaxVoiceSeconds = limits.MaxVoiceSeconds;
            _appSettings.MaxCallMinutes = limits.MaxCallMinutes;
            _appSettings.MaxFileBytes = limits.MaxFileBytes;
            AppSettingsStore.Save(_appSettings);
            _suppressSettingsSave = true;
            if (MaxTextLengthBox is not null) MaxTextLengthBox.Text = limits.MaxTextLength.ToString();
            if (MaxVoiceSecondsBox is not null) MaxVoiceSecondsBox.Text = limits.MaxVoiceSeconds.ToString();
            if (MaxCallMinutesBox is not null) MaxCallMinutesBox.Text = limits.MaxCallMinutes.ToString();
            if (MaxFileBytesBox is not null) MaxFileBytesBox.Text = limits.MaxFileBytes.ToString();
            _suppressSettingsSave = false;
            if (LimitsHintText is not null) LimitsHintText.Text = "Limits are synced from the server.";
        }
        catch
        {
            if (LimitsHintText is not null) LimitsHintText.Text = "Server limits are unavailable. Local values are used.";
        }
    }

    private void SaveLimitsButton_Click(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(MaxTextLengthBox?.Text, out int text)) _appSettings.MaxTextLength = Math.Clamp(text, 100, 100000);
        if (int.TryParse(MaxVoiceSecondsBox?.Text, out int voice)) _appSettings.MaxVoiceSeconds = Math.Clamp(voice, 1, 3600);
        if (int.TryParse(MaxCallMinutesBox?.Text, out int call)) _appSettings.MaxCallMinutes = Math.Max(0, call);
        if (long.TryParse(MaxFileBytesBox?.Text, out long file)) _appSettings.MaxFileBytes = Math.Clamp(file, 1024, 1024L * 1024 * 1024);
        AppSettingsStore.Save(_appSettings);
        ApplyFeatureSettingsToUi();
        if (LimitsHintText is not null) LimitsHintText.Text = "Limits saved locally. Server values may override them on reconnect.";
    }

    private void ClearCacheButton_Click(object sender, RoutedEventArgs e)
    {
        long bytes = CacheService.EstimateSize();
        long removed = CacheService.Clear();
        if (CacheSizeText is not null)
            CacheSizeText.Text = removed > 0 || bytes > 0
                ? $"About {bytes / (1024.0 * 1024.0):F1} MB will be removed on restart."
                : "Cache is already empty.";
        AppLog.Info("Cache cleanup scheduled.");
    }

    private void UpdateCacheSizeText()
    {
        if (CacheSizeText is null) return;
        long bytes = CacheService.EstimateSize();
        CacheSizeText.Text = bytes > 0 ? $"WebView2 cache: {bytes / (1024.0 * 1024.0):F1} MB" : "WebView2 cache: empty";
    }

    private void OpenAdminPanelButton_Click(object sender, RoutedEventArgs e)
    {
        if (AdminPanel is null) return;
        AdminPanel.Visibility = Visibility.Visible;
        FadeIn(AdminPanel);
    }

    private void AdminCloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (AdminPanel is not null) AdminPanel.Visibility = Visibility.Collapsed;
    }

    private async void AdminLoadLogsButton_Click(object sender, RoutedEventArgs e)
    {
        string secret = AdminSecretBox?.Password ?? "";
        if (string.IsNullOrWhiteSpace(secret))
        {
            if (AdminStatusText is not null) AdminStatusText.Text = "Enter the admin secret first.";
            return;
        }
        try
        {
            IReadOnlyList<string> lines = await _api.GetAdminLogsAsync(secret, 200);
            if (AdminLogsList is not null) AdminLogsList.ItemsSource = lines;
            if (AdminStatusText is not null) AdminStatusText.Text = $"Loaded {lines.Count} log lines.";
        }
        catch (Exception ex)
        {
            if (AdminStatusText is not null) AdminStatusText.Text = "Could not load logs: " + ex.Message;
        }
    }

    private async void AdminIssueTokenButton_Click(object sender, RoutedEventArgs e)
    {
        string secret = AdminSecretBox?.Password ?? "";
        if (string.IsNullOrWhiteSpace(secret))
        {
            if (AdminStatusText is not null) AdminStatusText.Text = "Enter the admin secret first.";
            return;
        }
        try
        {
            string token = await _api.IssueAdminTokenAsync(secret, "Issued from GoPing client");
            if (AdminTokenText is not null) AdminTokenText.Text = token;
            if (AdminStatusText is not null) AdminStatusText.Text = "Token issued. Copy it into the sign-in window.";
        }
        catch (Exception ex)
        {
            if (AdminStatusText is not null) AdminStatusText.Text = "Could not issue token: " + ex.Message;
        }
    }

    private void AttachButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Attach any file",
            Filter = "All files|*.*",
            Multiselect = false
        };
        if (dialog.ShowDialog() != true) return;
        string ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();
        string kind = new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp" }.Contains(ext) ? "photo"
            : new[] { ".mp4", ".webm", ".mov" }.Contains(ext) ? "video" : "file";
        if (string.IsNullOrWhiteSpace(_selectedChatId))
        {
            SetChatStatus("Select a chat first.", true);
            return;
        }
        _ = UploadSelectedFileAsync(dialog.FileName, kind);
    }

    private async Task UploadSelectedFileAsync(string path, string kind)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length > _appSettings.MaxFileBytes)
            {
                SetChatStatus($"File is too large. Limit is {_appSettings.MaxFileBytes / (1024 * 1024)} MB.", true);
                return;
            }
            SetChatStatus("Uploading " + Path.GetFileName(path) + "…", false);
            var upload = new MediaUploadService(_api);
            var progress = new Progress<double>(p => SetChatStatus($"Uploading {Path.GetFileName(path)}… {p:F0}%", false));
            await upload.UploadAsync(_selectedChatId!, path, kind, _appSettings.MaxFileBytes, progress);
            SetChatStatus("File sent.", false);
            await LoadMessagesAsync();
        }
        catch (Exception ex)
        {
            SetChatStatus("Upload failed: " + ex.Message, true);
            AppLog.Error("Media upload failed: " + ex.Message);
        }
    }

    private void PollButton_Click(object sender, RoutedEventArgs e)
    {
        if (PollComposerPanel is null) return;
        PollComposerPanel.Visibility = PollComposerPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;
        if (PollComposerPanel.Visibility == Visibility.Visible)
            PollQuestionBox?.Focus();
    }

    private void PollCancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (PollComposerPanel is not null) PollComposerPanel.Visibility = Visibility.Collapsed;
        if (PollQuestionBox is not null) PollQuestionBox.Text = "";
        if (PollOptionsBox is not null) PollOptionsBox.Text = "";
    }

    private async void PollCreateButton_Click(object sender, RoutedEventArgs e)
    {
        string question = PollQuestionBox?.Text.Trim() ?? "";
        var options = (PollOptionsBox?.Text ?? "")
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(o => o.Trim()).Where(o => o.Length > 0).Take(10).ToList();
        if (string.IsNullOrWhiteSpace(question) || options.Count < 2)
        {
            SetChatStatus("A poll needs a question and at least two options.", true);
            return;
        }
        if (string.IsNullOrWhiteSpace(_selectedChatId)) return;
        try
        {
            await _api.CreatePollAsync(_selectedChatId, question, options);
            PollCancelButton_Click(sender, e);
            await LoadMessagesAsync();
        }
        catch (Exception ex)
        {
            SetChatStatus("Poll was not created: " + ex.Message, true);
        }
    }

    internal UIElement BuildPollContent(ChatMessage message)
    {
        ParsedPoll? parsed = message.ParsePoll();
        var panel = new StackPanel { MinWidth = 220 };
        if (parsed is null)
        {
            panel.Children.Add(new TextBlock { Text = "Poll", FontSize = 13 });
            return panel;
        }

        panel.Children.Add(new TextBlock
        {
            Text = parsed.Question,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });

        int total = parsed.PollOptions.Sum(o => o.Votes);
        foreach (PollOption option in parsed.PollOptions)
        {
            var optionButton = new Button
            {
                Content = total > 0
                    ? $"{option.Text}   {option.Votes} ({(option.Votes * 100.0 / total):F0}%)"
                    : option.Text,
                Margin = new Thickness(0, 0, 0, 6),
                Height = 30,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 0, 10, 0),
                Cursor = Cursors.Hand
            };
            if (Application.Current?.TryFindResource("SecondaryButton") is Style style)
                optionButton.Style = style;
            string pollId = parsed.PollId;
            string optionId = option.Id;
            optionButton.Click += (_, _) => _ = VotePollAsync(message.ChatId, pollId, optionId);
            panel.Children.Add(optionButton);
        }

        if (total > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"{total} vote{(total == 1 ? "" : "s")}",
                FontSize = 10,
                Margin = new Thickness(0, 2, 0, 0),
                Foreground = Brushes.Gray
            });
        }
        return panel;
    }

    private async Task VotePollAsync(string chatId, string pollId, string optionId)
    {
        try
        {
            await _api.VotePollAsync(chatId, pollId, optionId);
            await LoadMessagesAsync();
        }
        catch (Exception ex)
        {
            SetChatStatus("Vote failed: " + ex.Message, true);
        }
    }

    internal UIElement BuildMediaContent(ChatMessage message)
    {
        MediaPayload? media = message.ParseMedia();
        var panel = new StackPanel { MinWidth = 220, MaxWidth = 360 };
        if (media is null)
        {
            panel.Children.Add(new TextBlock { Text = "Attachment", FontSize = 13 });
            return panel;
        }

        bool isPhoto = string.Equals(media.Kind, "photo", StringComparison.OrdinalIgnoreCase);
        bool isVideo = string.Equals(media.Kind, "video", StringComparison.OrdinalIgnoreCase);
        string glyph = isVideo ? "\uE714" : isPhoto ? "\uE91B" : FileTypeLabel(media.FileName);

        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(8),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = "Open preview"
        };
        if (isPhoto)
        {
            card.Padding = new Thickness(0);
            card.BorderThickness = new Thickness(0);
            card.Background = Brushes.Transparent;
        }
        else
        {
            card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        }
        card.MouseEnter += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        card.MouseLeave += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var cardContent = new StackPanel();
        if (isPhoto)
        {
            var placeholderIcon = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 34,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            placeholderIcon.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var placeholder = new Border
            {
                Width = 300,
                Height = 190,
                CornerRadius = new CornerRadius(10),
                Child = placeholderIcon
            };
            placeholder.SetResourceReference(Border.BackgroundProperty, "SurfaceHoverBrush");

            var thumbnail = new Image
            {
                Tag = message.Id,
                Width = 300,
                Height = 190,
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            var stage = new Grid { Width = 300, Height = 190 };
            stage.Children.Add(placeholder);
            stage.Children.Add(thumbnail);
            cardContent.Children.Add(stage);
            _ = LoadMediaThumbnailAsync(ResolveMediaUrl(media.Url), thumbnail, placeholder, message.Id);
        }
        else
        {
            var tileIcon = new TextBlock
            {
                Text = glyph,
                FontFamily = isVideo ? new FontFamily("Segoe MDL2 Assets") : new FontFamily("Segoe UI"),
                FontSize = isVideo ? 20 : 10,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (isVideo) tileIcon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            else tileIcon.Foreground = FileTypeBrush(media.FileName);
            var tile = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(10),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = tileIcon
            };
            tile.SetResourceReference(Border.BackgroundProperty, "SurfaceHoverBrush");

            var caption = new StackPanel { Margin = new Thickness(10, 2, 0, 0) };
            caption.Children.Add(new TextBlock
            {
                Text = media.FileName,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 250
            });
            caption.Children.Add(new TextBlock
            {
                Text = media.Kind.ToUpperInvariant()
                    + (media.SizeBytes > 0 ? "  ·  " + FormatSize(media.SizeBytes) : ""),
                FontSize = 11,
                Margin = new Thickness(0, 3, 0, 0)
            });
            foreach (TextBlock label in caption.Children.OfType<TextBlock>())
                label.SetResourceReference(TextBlock.ForegroundProperty,
                    label.FontSize > 12 ? "TextBrush" : "MutedBrush");

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(tile, 0);
            Grid.SetColumn(caption, 1);
            row.Children.Add(tile);
            row.Children.Add(caption);
            cardContent.Children.Add(row);
        }

        if (isPhoto)
        {
            var name = new TextBlock
            {
                Text = media.FileName,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(4, 8, 4, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            cardContent.Children.Add(name);
        }

        var metaLine = new TextBlock
        {
            Text = media.Kind.ToUpperInvariant()
                + (media.SizeBytes > 0 ? "  ·  " + FormatSize(media.SizeBytes) : ""),
            FontSize = 10,
            Margin = new Thickness(4, 3, 4, 0)
        };
        metaLine.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        if (isPhoto) cardContent.Children.Add(metaLine);

        card.Child = cardContent;
        card.MouseLeftButtonUp += (_, _) => OpenMediaPreview(media.Url, media.FileName, media.Kind);
        panel.Children.Add(card);
        return panel;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024L)
            return (bytes / (1024.0 * 1024.0)).ToString("F1") + " MB";
        return Math.Max(1, bytes / 1024).ToString() + " KB";
    }

    private static string FileExtension(string fileName)
    {
        int dot = fileName.LastIndexOf('.');
        return dot >= 0 && dot < fileName.Length - 1
            ? fileName[(dot + 1)..].ToLowerInvariant()
            : "file";
    }

    private static string FileTypeLabel(string fileName)
    {
        string extension = FileExtension(fileName);
        return extension.Length == 0 ? "FILE" : extension[..Math.Min(4, extension.Length)].ToUpperInvariant();
    }

    private static Brush FileTypeBrush(string fileName) => FileExtension(fileName) switch
    {
        "apk" => new SolidColorBrush(Color.FromRgb(0xE8, 0x89, 0x0C)),
        "pdf" => new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38)),
        "doc" or "docx" or "rtf" => new SolidColorBrush(Color.FromRgb(0x2B, 0x6C, 0xB0)),
        "xls" or "xlsx" or "csv" => new SolidColorBrush(Color.FromRgb(0x21, 0x7A, 0x45)),
        "ppt" or "pptx" => new SolidColorBrush(Color.FromRgb(0xB7, 0x79, 0x1F)),
        "zip" or "7z" or "rar" or "tar" or "gz" => new SolidColorBrush(Color.FromRgb(0x6B, 0x46, 0xC1)),
        "mp3" or "ogg" or "wav" or "m4a" or "flac" => new SolidColorBrush(Color.FromRgb(0x0E, 0x74, 0x90)),
        "txt" or "json" or "xml" or "yaml" or "yml" => new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69)),
        "exe" or "msi" => new SolidColorBrush(Color.FromRgb(0x43, 0x38, 0xCA)),
        _ => (Brush)(Application.Current?.TryFindResource("AccentBrush") ?? Brushes.DeepSkyBlue),
    };

    private async Task LoadMediaThumbnailAsync(
        string url, Image thumbnail, Border placeholder, string messageId)
    {
        BitmapImage? image = await _mediaImages.LoadAsync(url, 360).ConfigureAwait(true);
        if (image is null) return;
        // The row may already have been recycled by RenderMessages.
        if (!string.Equals(thumbnail.Tag as string, messageId, StringComparison.OrdinalIgnoreCase)
            && thumbnail.Tag is not null) return;
        thumbnail.Source = image;
        thumbnail.Visibility = Visibility.Visible;
        placeholder.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Normalizes media paths against the active server. The server may return
    /// absolute URLs built from PUBLIC_BASE_URL; those must be fetched from the
    /// server this client is actually connected to.
    /// </summary>
    private string ResolveMediaUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        string value = url.Trim();
        if (value.StartsWith("//", StringComparison.Ordinal)) value = "https:" + value;

        Uri baseUri = new(_api.BaseUrl);
        if (Uri.TryCreate(value, UriKind.Absolute, out Uri? absolute)
            && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
        {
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

        return baseUri.GetLeftPart(UriPartial.Authority)
            + (value.StartsWith('/') ? value : "/" + value);
    }

    internal async void OpenMediaPreview(string url, string fileName, string kind)
    {
        if (MediaPreviewOverlay is null) return;
        _activeMediaPath = ResolveMediaUrl(url);
        _activeMedia = new MediaPayload(_activeMediaPath, fileName, 0, "", kind);
        _activeMediaSavedPath = null;
        if (MediaFileNameText is not null) MediaFileNameText.Text = fileName;

        bool isVideo = string.Equals(kind, "video", StringComparison.OrdinalIgnoreCase);
        MediaPreviewImage.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;
        MediaPreviewVideo.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        MediaVideoControls.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        MediaPreviewHint.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;
        MediaPreviewImage.Source = null;
        MediaPreviewVideo.Source = null;
        MediaPreviewVideo.SpeedRatio = 1;
        MediaSpeedButton.Content = "1×";
        _mediaPositionTimer.Stop();
        SetMediaPlaying(false);
        _mediaSeeking = false;
        MediaSeekSlider.Value = 0;
        MediaPositionText.Text = "0:00 / 0:00";
        MediaDownloadProgress.Value = 0;
        MediaDownloadProgress.Visibility = Visibility.Visible;
        MediaDownloadStatusText.Text = "Downloading " + fileName;
        MediaPreviewOverlay.Visibility = Visibility.Visible;

        try
        {
            // Every opened photo/video is saved to Downloads\GoPing Desktop with
            // visible progress, then played directly from that local file.
            string saved = await SaveActiveMediaAsync().ConfigureAwait(true);
            if (isVideo)
            {
                MediaPreviewVideo.Source = new Uri(saved);
                try
                {
                    MediaPreviewVideo.Play();
                    SetMediaPlaying(true);
                    _mediaPositionTimer.Start();
                }
                catch { /* source may be declined by the decoder */ }
            }
            else
            {
                BitmapImage? image = await _mediaImages
                    .LoadFromFileAsync(saved, 1920).ConfigureAwait(true);
                if (image is null) throw new InvalidOperationException("Unsupported or corrupted image format.");
                MediaPreviewImage.Source = image;
            }
        }
        catch (Exception ex)
        {
            MediaDownloadStatusText.Text = "Download failed";
            MediaDownloadProgress.Visibility = Visibility.Collapsed;
            if (MediaFileNameText is not null)
                MediaFileNameText.Text = fileName + " — " + ex.Message;
            SetChatStatus("Could not open media: " + ex.Message, true);
        }
    }

    /// <summary>Streams the active media into the GoPing Desktop download folder.</summary>
    private async Task<string> SaveActiveMediaAsync()
    {
        if (_activeMedia is null) throw new InvalidOperationException("No media selected.");

        var progress = new Progress<double>(value =>
        {
            MediaDownloadProgress.Visibility = Visibility.Visible;
            MediaDownloadProgress.Value = value;
            MediaDownloadStatusText.Text = $"Downloading {value:F0}%";
        });
        string? cached = _mediaImages.TryGetCachedFilePath(_activeMedia.Url, _activeMedia.FileName);
        string path = cached ?? await _mediaImages
            .DownloadToFileAsync(_activeMedia.Url, _activeMedia.FileName, progress)
            .ConfigureAwait(true);
        _activeMediaSavedPath = path;
        MediaDownloadProgress.Visibility = Visibility.Collapsed;
        MediaDownloadStatusText.Text = (cached is null ? "Saved to " : "Opened cached ") + path;
        return path;
    }

    internal void CloseMediaPreview()
    {
        if (MediaPreviewOverlay is null) return;
        _mediaPositionTimer.Stop();
        SetMediaPlaying(false);
        try { MediaPreviewVideo.Stop(); } catch { /* MediaElement may still be initializing */ }
        MediaPreviewVideo.Source = null;
        MediaPreviewImage.Source = null;
        MediaVideoControls.Visibility = Visibility.Collapsed;
        MediaPreviewHint.Visibility = Visibility.Visible;
        MediaPreviewOverlay.Visibility = Visibility.Collapsed;
        MediaDownloadProgress.Visibility = Visibility.Collapsed;
        MediaDownloadStatusText.Text = string.Empty;
        _activeMedia = null;
        _activeMediaSavedPath = null;
    }

    private void MediaCloseButton_Click(object sender, RoutedEventArgs e) => CloseMediaPreview();

    private void SetMediaPlaying(bool playing)
    {
        _mediaPlaying = playing;
        MediaPlayPauseButton.Content = playing ? "\u2759\u2759" : "\u25B6";
        MediaPlayPauseButton.ToolTip = playing ? "Pause" : "Play";
    }

    private void MediaPlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (MediaPreviewVideo.Visibility != Visibility.Visible) return;
        if (_mediaPlaying)
        {
            MediaPreviewVideo.Pause();
            SetMediaPlaying(false);
        }
        else
        {
            MediaPreviewVideo.Play();
            SetMediaPlaying(true);
            _mediaPositionTimer.Start();
        }
    }

    private void MediaPreviewVideo_MediaOpened(object sender, RoutedEventArgs e) => UpdateMediaPosition();

    private void MediaPreviewVideo_MediaEnded(object sender, RoutedEventArgs e)
    {
        SetMediaPlaying(false);
        _mediaPositionTimer.Stop();
        MediaSeekSlider.Value = 0;
        MediaPositionText.Text = "0:00 / " + MediaPositionText.Text.Split('/').LastOrDefault()?.Trim();
    }

    private void MediaSeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => _mediaSeeking = true;

    private void MediaSeekSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        => _mediaSeeking = false;

    private void MediaSeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_mediaSeeking || MediaPreviewVideo.Visibility != Visibility.Visible) return;
        if (!MediaPreviewVideo.NaturalDuration.HasTimeSpan) return;
        double total = MediaPreviewVideo.NaturalDuration.TimeSpan.TotalSeconds;
        MediaPreviewVideo.Position = TimeSpan.FromSeconds(e.NewValue / 1000.0 * total);
    }

    private void MediaVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MediaPreviewVideo is not null) MediaPreviewVideo.Volume = e.NewValue;
    }

    private void MediaSpeedButton_Click(object sender, RoutedEventArgs e)
    {
        double[] speeds = new[] { 0.75, 1, 1.25, 1.5, 2 };
        double current = MediaPreviewVideo.SpeedRatio;
        int index = Array.FindIndex(speeds, value => Math.Abs(value - current) < 0.01);
        double next = speeds[(index + 1) % speeds.Length];
        MediaPreviewVideo.SpeedRatio = next;
        MediaSpeedButton.Content = next.ToString("0.##", CultureInfo.InvariantCulture) + "×";
    }

    private static string FormatMediaTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        int whole = (int)seconds;
        return (whole / 60) + ":" + (whole % 60).ToString("00", CultureInfo.InvariantCulture);
    }

    private void UpdateMediaPosition()
    {
        if (MediaPreviewVideo.Visibility != Visibility.Visible) return;
        double total = MediaPreviewVideo.NaturalDuration.HasTimeSpan
            ? MediaPreviewVideo.NaturalDuration.TimeSpan.TotalSeconds
            : 0;
        double position = MediaPreviewVideo.Position.TotalSeconds;
        MediaPositionText.Text = FormatMediaTime(position) + " / " + FormatMediaTime(total);
        if (!_mediaSeeking)
            MediaSeekSlider.Value = total > 0
                ? Math.Clamp(position / total * 1000.0, 0, 1000)
                : 0;
    }

    private void MediaPreviewBackdrop_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => CloseMediaPreview();

    private void MediaPreviewStage_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => e.Handled = true;

    private async void MediaSaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeMedia is null) return;
        try
        {
            await SaveActiveMediaAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            SetChatStatus("Save failed: " + ex.Message, true);
        }
    }

    private async void MediaOpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeMedia is null) return;
        try
        {
            string path = _activeMediaSavedPath ?? await SaveActiveMediaAsync().ConfigureAwait(true);
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch (Exception ex)
        {
            SetChatStatus("Open folder failed: " + ex.Message, true);
        }
    }

    internal void IncrementUnread(string chatId)
    {
        if (string.Equals(chatId, _selectedChatId, StringComparison.OrdinalIgnoreCase)) return;
        _unreadCounts[chatId] = _unreadCounts.TryGetValue(chatId, out int n) ? n + 1 : 1;
        ApplyUnreadBadges();
    }

    internal void ClearUnread(string chatId)
    {
        if (_unreadCounts.Remove(chatId)) ApplyUnreadBadges();
    }

    private void ApplyUnreadBadges()
    {
        for (int i = 0; i < _chatItems.Count; i++)
        {
            ChatSummary chat = _chatItems[i];
            int count = _unreadCounts.TryGetValue(chat.Id, out int n) ? n : 0;
            if (chat.UnreadCount != count) _chatItems[i] = chat with { UnreadCount = count };
        }
    }

    private void NotifyTyping()
    {
        if (!_appSettings.ExperimentalTyping || string.IsNullOrWhiteSpace(_selectedChatId)) return;
        _typingChatId = _selectedChatId;
        _typingTimer.Stop();
        _typingTimer.Start();
        _ = _api.SendTypingAsync(_selectedChatId);
    }

    internal void ShowPeerTyping(string chatId)
    {
        if (!_appSettings.ExperimentalTyping) return;
        if (!string.Equals(chatId, _selectedChatId, StringComparison.OrdinalIgnoreCase)) return;
        if (ChatStatusText is not null)
        {
            ChatStatusText.Text = "typing…";
            ChatStatusText.Opacity = 1;
        }
        _ = RestoreStatusAfterTypingAsync(chatId);
    }

    private async Task RestoreStatusAfterTypingAsync(string chatId)
    {
        await Task.Delay(2200);
        if (string.Equals(chatId, _selectedChatId, StringComparison.OrdinalIgnoreCase))
            UpdatePresenceStatus();
    }

    internal void ShowNativeMessageNotification(string title, string body, string? chatId)
    {
        if (!_appSettings.NativeNotifications) return;
        NotificationService.ShowMessage(title, body, chatId is null ? null
            : new NotificationAction("Open", () => Dispatcher.Invoke(() => _ = OpenChatFromNotificationAsync(chatId))));
    }

    internal bool IsVoiceListened(string messageId) => _listenedVoices.Contains(messageId);

    internal void MarkVoiceListened(string messageId)
    {
        if (_listenedVoices.Add(messageId))
            AppLog.Debug("Voice message listened: " + messageId);
    }

    internal static readonly double[] VoiceSpeeds = [1, 1.25, 1.5, 2, 3, 4];

    /// <summary>Скорость общая для всех голосовых сообщений — как в Telegram.</summary>
    internal double GetVoiceSpeed()
    {
        double speed = _appSettings.VoiceSpeed;
        return VoiceSpeeds.Any(value => Math.Abs(value - speed) < 0.01) ? speed : 1.0;
    }

    internal double CycleVoiceSpeed()
    {
        double current = GetVoiceSpeed();
        int index = Array.FindIndex(VoiceSpeeds, value => Math.Abs(value - current) < 0.01);
        double next = VoiceSpeeds[(index + 1) % VoiceSpeeds.Length];
        _appSettings.VoiceSpeed = next;
        AppSettingsStore.Save(_appSettings);
        return next;
    }

    internal void ApplyLimitsFromRealtime(LimitsConfig limits)
    {
        _appSettings.MaxTextLength = limits.MaxTextLength;
        _appSettings.MaxVoiceSeconds = limits.MaxVoiceSeconds;
        _appSettings.MaxCallMinutes = limits.MaxCallMinutes;
        _appSettings.MaxFileBytes = limits.MaxFileBytes;
        AppSettingsStore.Save(_appSettings);
        ApplyFeatureSettingsToUi();
        AppLog.Info("Server limits applied in real time.");
    }
}
