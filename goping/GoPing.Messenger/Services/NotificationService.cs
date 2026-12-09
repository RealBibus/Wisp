using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace GoPing.Services;

public sealed record NotificationAction(string Text, Action OnClick);

/// <summary>Стилизованные тосты-уведомления в едином стиле приложения.
/// Все карточки живут в ОДНОМ окне-хосте (без россыпи отдельных окон):
/// новые выезжают справа с анимацией, при двух и более уведомлениях
/// появляется кнопка «Скрыть всё».</summary>
public static class NotificationService
{
    /// <summary>Максимум карточек одновременно (настройки); лишние сбрасываются.</summary>
    public static int MaxVisible { get; set; } = 3;
    /// <summary>"Native" — свои карточки; "System" — тосты Windows.</summary>
    public static string Style { get; set; } = "Native";

    private static NotificationHost? _host;
    private static readonly object HostLock = new();

    public static void ShowMessage(string title, string body, NotificationAction? action = null)
        => Show(title, body, action, toastIcon: "Message");

    public static void ShowCall(string title, string body, NotificationAction? action = null)
        => Show(title, body, action, toastIcon: "Phone");

    public static void ShowUpdateReady(UpdateInfo info, NotificationAction action)
        => Show("Update ready", $"GoPing {info.Version} is downloaded.", action, toastIcon: "Download");

    public static void ShowUpdateApplied(UpdateCompletionNotice notice)
        => Show("Update installed", $"GoPing was updated to {notice.Version}.", null, toastIcon: "Check");

    public static void Show(string title, string body, NotificationAction? action = null,
        TimeSpan? lifetime = null, string toastIcon = "Message")
    {
        void Run()
        {
            if (string.Equals(Style, "System", StringComparison.OrdinalIgnoreCase))
            {
                ShowSystemToast(title, body);
                return;
            }
            lock (HostLock)
            {
                _host ??= new NotificationHost();
                _host.Push(title, body, action, lifetime ?? TimeSpan.FromSeconds(7), toastIcon);
            }
        }
        if (Dispatcher.UIThread.CheckAccess()) Run();
        else Dispatcher.UIThread.Post(Run);
    }

    public static void Clear()
    {
        void Run()
        {
            lock (HostLock) _host?.HideAll();
        }
        if (Dispatcher.UIThread.CheckAccess()) Run();
        else Dispatcher.UIThread.Post(Run);
    }

    /// <summary>Shows a Windows toast via Windows Runtime from PowerShell (the app
    /// targets plain net10.0, so WinRT APIs are not referenced directly). The script
    /// goes through -EncodedCommand so titles/bodies need no shell escaping.
    /// Fire-and-forget.</summary>
    private static void ShowSystemToast(string title, string body)
    {
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                string script = $"""
[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] > $null
$xml = [Windows.UI.Notifications.ToastNotificationManager]::GetTemplateContent([Windows.UI.Notifications.ToastTemplateType]::ToastText02)
$texts = $xml.GetElementsByTagName('text')
$texts.Item(0).AppendChild($xml.CreateTextNode('{title.Replace("'", "''")}')) > $null
$texts.Item(1).AppendChild($xml.CreateTextNode('{body.Replace("'", "''")}')) > $null
$toast = [Windows.UI.Notifications.ToastNotification]::new($xml)
[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('GoPing.GoPing').Show($toast)
""";
                // Base64 UTF-16LE payload: quoting can never mangle the text.
                string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
                using var process = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "powershell",
                        Arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + encoded,
                        CreateNoWindow = true,
                        UseShellExecute = false,
                    },
                };
                process.Start();
            }
            catch
            {
                // System notifications are best-effort; fall back to silence.
            }
        });
    }

    private const int ShadowRoom = 24;
    private const double CardWidth = 380;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Win32Point
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static extern bool GetCursorPos(out Win32Point point);

    /// <summary>Одно прозрачное окно-хост у нижнего правого края экрана: внутри
    /// стопка карточек и кнопка «Hide all». Показывается, пока есть карточки.</summary>
    private sealed class NotificationHost : Window
    {
        private readonly StackPanel _stack = new() { Spacing = 10 };
        private readonly Border _hideAllBar;
        private int _liveCards;

        public NotificationHost()
        {
            Width = CardWidth + 2 * ShadowRoom;
            SystemDecorations = SystemDecorations.None;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = Brushes.Transparent;
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };

            _hideAllBar = new Border
            {
                Margin = new Thickness(ShadowRoom, 0, ShadowRoom, 4),
                HorizontalAlignment = HorizontalAlignment.Right,
                IsVisible = false,
                Child = new Button
                {
                    Content = "Скрыть все",
                    FontSize = 12,
                    Padding = new Thickness(12, 4),
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(Color.FromRgb(56, 62, 72)),
                    Foreground = new SolidColorBrush(Color.FromRgb(206, 212, 220)),
                },
            };
            ((Button)_hideAllBar.Child!).Click += (_, _) => HideAll();

            var shell = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Children = { _hideAllBar, _stack },
            };
            Content = new Border { Padding = new Thickness(ShadowRoom), Child = shell };
            // Контент меняет высоту: держим хост прижатым к нижнему краю.
            PositionChanged += (_, _) => { };
        }

        public void Push(string title, string body, NotificationAction? action, TimeSpan lifetime, string toastIcon)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => Push(title, body, action, lifetime, toastIcon));
                return;
            }
            if (_liveCards >= Math.Max(1, MaxVisible)) return;

            var card = BuildCard(title, body, action, toastIcon);
            _stack.Children.Add(card);
            _liveCards++;
            _hideAllBar.IsVisible = _liveCards > 1;

            if (!IsVisible) PlaceAndShow();
            else PositionHost();

            _ = PlayEntranceAsync(card);

            var timer = new DispatcherTimer { Interval = lifetime };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                _ = RemoveCardAsync(card);
            };
            timer.Start();
        }

        private Border BuildCard(string title, string body, NotificationAction? action, string toastIcon)
        {
            Border card = null!;
            var content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            };

            var icon = new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.FromRgb(38, 55, 45)),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new Material.Icons.Avalonia.MaterialIcon
                {
                    Kind = Enum.TryParse(toastIcon, out Material.Icons.MaterialIconKind parsed)
                        ? parsed : Material.Icons.MaterialIconKind.Message,
                    Width = 18,
                    Height = 18,
                    Foreground = new SolidColorBrush(Color.FromRgb(91, 154, 116)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            content.Children.Add(icon);

            var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), Spacing = 3 };
            text.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(244, 246, 249)),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (!string.IsNullOrWhiteSpace(body))
            {
                text.Children.Add(new TextBlock
                {
                    Text = body,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(176, 182, 192)),
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 46,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            if (action is not null)
            {
                var button = new Button
                {
                    Content = action.Text,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 7, 0, 0),
                    Padding = new Thickness(12, 4),
                    FontSize = 12,
                    Background = new SolidColorBrush(Color.FromRgb(91, 154, 116)),
                    Foreground = Brushes.White,
                    CornerRadius = new CornerRadius(8),
                };
                button.Click += (_, _) =>
                {
                    try { action.OnClick(); } catch { }
                    _ = RemoveCardAsync(card);
                };
                text.Children.Add(button);
            }
            Grid.SetColumn(text, 1);
            content.Children.Add(text);

            var close = new Button
            {
                Content = "×",
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(Color.FromRgb(176, 182, 192)),
                CornerRadius = new CornerRadius(7),
            };
            Grid.SetColumn(close, 1);
            content.Children.Add(close);

            var cardBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(30, 34, 41)),
                CornerRadius = new CornerRadius(15),
                BorderBrush = new SolidColorBrush(Color.FromRgb(56, 62, 72)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 13, 12, 13),
                BoxShadow = BoxShadows.Parse("0 12 32 0 #66000000"),
                Child = content,
                // Стартовое состояние до анимации входа.
                Opacity = 0,
                RenderTransform = new TranslateTransform(60, 0),
            };
            card = cardBorder;
            close.Click += (_, _) => _ = RemoveCardAsync(card);
            card.PointerPressed += (_, _) =>
            {
                if (action is null) return;
                try { action.OnClick(); } catch { }
                _ = RemoveCardAsync(card);
            };

            return card;
        }

        private async System.Threading.Tasks.Task RemoveCardAsync(Border card)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => _ = RemoveCardAsync(card));
                return;
            }
            if (!ReferenceEquals(card.Parent, _stack)) return;
            try
            {
                var exit = new global::Avalonia.Animation.Animation
                {
                    Duration = TimeSpan.FromMilliseconds(160),
                    Easing = new global::Avalonia.Animation.Easings.CubicEaseIn(),
                    Children =
                    {
                        new global::Avalonia.Animation.KeyFrame
                        {
                            Cue = new global::Avalonia.Animation.Cue(0.0),
                            Setters =
                            {
                                new global::Avalonia.Styling.Setter(Border.OpacityProperty, 1.0),
                                new global::Avalonia.Styling.Setter(TranslateTransform.XProperty, 0d),
                            },
                        },
                        new global::Avalonia.Animation.KeyFrame
                        {
                            Cue = new global::Avalonia.Animation.Cue(1.0),
                            Setters =
                            {
                                new global::Avalonia.Styling.Setter(Border.OpacityProperty, 0.0),
                                new global::Avalonia.Styling.Setter(TranslateTransform.XProperty, 60d),
                            },
                        },
                    },
                };
                await exit.RunAsync(card);
            }
            catch { /* анимация не критична */ }
            if (ReferenceEquals(card.Parent, _stack)) _stack.Children.Remove(card);
            _liveCards--;
            _hideAllBar.IsVisible = _liveCards > 1;
            if (_liveCards == 0) Hide();
            else PositionHost();
        }

        public void HideAll()
        {
            var cards = _stack.Children.OfType<Border>().ToList();
            foreach (var card in cards) _ = RemoveCardAsync(card);
        }

        private void PlaceAndShow()
        {
            PositionHost();
            Show();
            Dispatcher.UIThread.Post(PositionHost);
        }

        /// <summary>Хост прижат к правому нижнему углу экрана под курсором.</summary>
        private void PositionHost()
        {
            Screen? screen = null;
            if (OperatingSystem.IsWindows() && GetCursorPos(out Win32Point cursor))
                screen = Screens.ScreenFromPoint(new PixelPoint(cursor.X, cursor.Y));
            screen ??= Screens.Primary;
            if (screen is null) return;
            PixelRect area = screen.WorkingArea;
            double scale = RenderScaling <= 0 ? 1 : RenderScaling;
            double height = Bounds.Height * scale;
            double width = Width * scale;
            int x = (int)Math.Round(area.X + area.Width - 16 - ShadowRoom * scale - width + ShadowRoom * scale);
            int y = (int)Math.Round(area.Y + area.Height - 16 - ShadowRoom * scale - height);
            Position = new PixelPoint(x, Math.Max(area.Y + 8, y));
        }

        private static async System.Threading.Tasks.Task PlayEntranceAsync(Border card)
        {
            var animation = new global::Avalonia.Animation.Animation
            {
                Duration = TimeSpan.FromMilliseconds(240),
                Easing = new global::Avalonia.Animation.Easings.CubicEaseOut(),
                Children =
                {
                    new global::Avalonia.Animation.KeyFrame
                    {
                        Cue = new global::Avalonia.Animation.Cue(0.0),
                        Setters =
                        {
                            new global::Avalonia.Styling.Setter(Border.OpacityProperty, 0.0),
                            new global::Avalonia.Styling.Setter(TranslateTransform.XProperty, 60d),
                        },
                    },
                    new global::Avalonia.Animation.KeyFrame
                    {
                        Cue = new global::Avalonia.Animation.Cue(1.0),
                        Setters =
                        {
                            new global::Avalonia.Styling.Setter(Border.OpacityProperty, 1.0),
                            new global::Avalonia.Styling.Setter(TranslateTransform.XProperty, 0d),
                        },
                    },
                },
            };
            try
            {
                await animation.RunAsync(card);
                card.Opacity = 1;
                if (card.RenderTransform is TranslateTransform translate) translate.X = 0;
            }
            catch
            {
                card.Opacity = 1;
            }
        }
    }
}
