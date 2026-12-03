using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace GoPing.Services;

public sealed record NotificationAction(string Text, Action OnClick);

/// <summary>Lightweight, focus-stealing-free toast cards for desktop notifications.</summary>
public static class NotificationService
{
    private static readonly List<Window> Active = new();
    /// <summary>Max cards visible at once (settings); extra notifications are dropped.</summary>
    public static int MaxVisible { get; set; } = 3;
    /// <summary>"Native" — own toast cards; "System" — Windows notifications.</summary>
    public static string Style { get; set; } = "Native";
    private static readonly IBrush Surface = new SolidColorBrush(Color.FromRgb(30, 34, 41));
    private static readonly IBrush BorderBrush = new SolidColorBrush(Color.FromRgb(56, 62, 72));
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.FromRgb(244, 246, 249));
    private static readonly IBrush MutedBrush = new SolidColorBrush(Color.FromRgb(176, 182, 192));
    private static readonly IBrush AccentBrush = new SolidColorBrush(Color.FromRgb(91, 154, 116));
    private static readonly IBrush AccentSoft = new SolidColorBrush(Color.FromRgb(38, 55, 45));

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
            // Cap the number of simultaneously visible native cards.
            if (Active.Count >= Math.Max(1, MaxVisible)) return;
            var window = new ToastWindow(title, body, action, lifetime ?? TimeSpan.FromSeconds(7), toastIcon);
            Active.Add(window);
            window.Closed += (_, _) =>
            {
                Active.Remove(window);
                Reposition();
            };
            window.Opened += (_, _) => Reposition();
            window.Show();
            Reposition();
            Dispatcher.UIThread.Post(Reposition);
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

    public static void Clear()
    {
        void Run()
        {
            foreach (Window window in Active.ToList())
                window.Close();
            Active.Clear();
        }
        if (Dispatcher.UIThread.CheckAccess()) Run();
        else Dispatcher.UIThread.Post(Run);
    }

    /// <summary>Stacks toasts from the bottom right corner of the screen where the
    /// mouse cursor is (multi-monitor), falling back to the primary screen.</summary>
    private static void Reposition()
    {
        if (Active.Count == 0) return;
        Screen? screen = null;
        if (OperatingSystem.IsWindows() && GetCursorPos(out Win32Point cursor))
            screen = Active[0].Screens.ScreenFromPoint(new PixelPoint(cursor.X, cursor.Y));
        screen ??= Active[0].Screens.Primary;
        if (screen is null) return;
        PixelRect area = screen.WorkingArea;
        double scale = Active[0].RenderScaling <= 0 ? 1 : Active[0].RenderScaling;
        double cardBottom = area.Y + area.Height - 16;
        foreach (Window window in Active.AsEnumerable().Reverse())
        {
            double shadowPx = ShadowRoom * scale;
            double cardWidth = Math.Max(120, (window.Width - 2 * ShadowRoom) * scale);
            double cardHeight = Math.Max(80, (window.Bounds.Height - 2 * ShadowRoom) * scale);
            // The card (not the shadow room) must sit 16px from the screen edges.
            int x = (int)Math.Round(area.X + area.Width - 16 - shadowPx - cardWidth);
            int y = (int)Math.Round(cardBottom - shadowPx - cardHeight);
            y = Math.Max(area.Y + 8, y);
            window.Position = new PixelPoint(x, y);
            cardBottom = y + shadowPx - 10;
        }
    }

    private sealed class ToastWindow : Window
    {
        private readonly DispatcherTimer _timer;

        public ToastWindow(string title, string body, NotificationAction? action,
            TimeSpan lifetime, string toastIcon)
        {
            Width = 380 + 2 * ShadowRoom;
            SizeToContent = SizeToContent.Height;
            SystemDecorations = SystemDecorations.None;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = Brushes.Transparent;
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };

            var content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                RowDefinitions = new RowDefinitions("Auto"),
            };

            var icon = new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(11),
                Background = AccentSoft,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new Material.Icons.Avalonia.MaterialIcon
                {
                    Kind = Enum.TryParse(toastIcon, out Material.Icons.MaterialIconKind parsed)
                        ? parsed : Material.Icons.MaterialIconKind.Message,
                    Width = 18,
                    Height = 18,
                    Foreground = AccentBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            content.Children.Add(icon);

            var text = new StackPanel
            {
                Margin = new Thickness(12, 0, 0, 0),
                Spacing = 3,
            };
            text.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (!string.IsNullOrWhiteSpace(body))
            {
                text.Children.Add(new TextBlock
                {
                    Text = body,
                    FontSize = 12,
                    Foreground = MutedBrush,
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
                    Background = AccentBrush,
                    Foreground = Brushes.White,
                    CornerRadius = new CornerRadius(8),
                };
                button.Click += (_, _) =>
                {
                    try { action.OnClick(); } catch { }
                    Close();
                };
                text.Children.Add(button);
            }
            Grid.SetColumn(text, 1);
            content.Children.Add(text);

            var grid = new Grid();
            grid.Children.Add(content);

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
                Foreground = MutedBrush,
                CornerRadius = new CornerRadius(7),
            };
            close.Click += (_, _) => Close();
            grid.Children.Add(close);

            var card = new Border
            {
                Background = Surface,
                CornerRadius = new CornerRadius(15),
                BorderBrush = BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 13, 12, 13),
                BoxShadow = BoxShadows.Parse("0 12 32 0 #66000000"),
                Child = grid,
                // Entrance: slide in from the right edge + fade, like Windows toasts.
                Opacity = 0,
                RenderTransform = new TranslateTransform(60, 0),
            };
            // Room for the soft shadow so it is never clipped into a square frame.
            var shell = new Border { Padding = new Thickness(ShadowRoom), Child = card };
            content.Margin = new Thickness(0);
            Content = shell;

            PointerPressed += (_, _) =>
            {
                if (action is null) return;
                try { action.OnClick(); } catch { }
                Close();
            };

            _timer = new DispatcherTimer { Interval = lifetime };
            _timer.Tick += (_, _) => { _timer.Stop(); Close(); };
            // Position before and after the layout settles: setting Position only
            // during Opened can leave the toast at the default (top-left) spot.
            Opened += (_, _) =>
            {
                _timer.Start();
                Reposition();
                global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    Reposition();
                    _ = PlayEntranceAsync(card);
                });
            };
        }
    }

    private static async global::System.Threading.Tasks.Task PlayEntranceAsync(Border card)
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

    private const int ShadowRoom = 24;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Win32Point
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static extern bool GetCursorPos(out Win32Point point);
}
