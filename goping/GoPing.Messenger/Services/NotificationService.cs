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

    public static void ShowMessage(string title, string body, NotificationAction? action = null)
        => Show(title, body, action);

    public static void ShowCall(string title, string body, NotificationAction? action = null)
        => Show(title, body, action);

    public static void ShowUpdateReady(UpdateInfo info, NotificationAction action)
        => Show("Update ready", $"GoPing {info.Version} is downloaded.", action);

    public static void ShowUpdateApplied(UpdateCompletionNotice notice)
        => Show("Update installed", $"GoPing was updated to {notice.Version}.", null);

    public static void Show(string title, string body, NotificationAction? action = null,
        TimeSpan? lifetime = null)
    {
        void Run()
        {
            var window = new ToastWindow(title, body, action, lifetime ?? TimeSpan.FromSeconds(6));
            Active.Add(window);
            window.Closed += (_, _) => Active.Remove(window);
            Position(window);
            window.Show();
        }

        if (Dispatcher.UIThread.CheckAccess()) Run();
        else Dispatcher.UIThread.Post(Run);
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

    private static void Position(Window window)
    {
        Screen? screen = window.Screens.Primary;
        if (screen is null) return;
        PixelRect area = screen.WorkingArea;
        double bottom = area.Y + area.Height - 12;
        foreach (Window other in Active.AsEnumerable().Reverse())
        {
            bottom -= 112;
            other.Position = new PixelPoint(
                area.X + area.Width - (int)other.Width - 12,
                Math.Max(area.Y + 8, (int)bottom));
            bottom -= 8;
        }
        window.Position = new PixelPoint(
            area.X + area.Width - (int)window.Width - 12,
            Math.Max(area.Y + 8, (int)bottom));
    }

    private sealed class ToastWindow : Window
    {
        private readonly DispatcherTimer _timer;

        public ToastWindow(string title, string body, NotificationAction? action, TimeSpan lifetime)
        {
            Width = 360;
            Height = 100;
            SystemDecorations = SystemDecorations.None;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = Brushes.Transparent;
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(32, 36, 43)),
                CornerRadius = new CornerRadius(12),
                BorderBrush = new SolidColorBrush(Color.FromRgb(70, 76, 86)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 12),
                Child = new Grid
                {
                    RowDefinitions = new RowDefinitions("Auto,*,Auto"),
                    Children =
                    {
                        new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
                        new TextBlock
                        {
                            Text = body,
                            Foreground = new SolidColorBrush(Color.FromRgb(200, 205, 213)),
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 4, 0, 4)
                        }
                    }
                }
            };
            var grid = (Grid)card.Child!;
            Grid.SetRow(grid.Children[1], 1);
            if (action is not null)
            {
                var button = new Button
                {
                    Content = action.Text,
                    HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right,
                    Padding = new Thickness(10, 4)
                };
                button.Click += (_, _) =>
                {
                    try { action.OnClick(); } catch { }
                    Close();
                };
                grid.Children.Add(button);
                Grid.SetRow(button, 2);
            }
            Content = card;

            _timer = new DispatcherTimer { Interval = lifetime };
            _timer.Tick += (_, _) => { _timer.Stop(); Close(); };
            Opened += (_, _) => _timer.Start();
        }
    }
}
