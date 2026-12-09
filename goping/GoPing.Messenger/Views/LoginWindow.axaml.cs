using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using GoPing.Models;
using GoPing.Services;

namespace GoPing;

public partial class LoginWindow : Window
{
    private static readonly Regex TokenPattern = new(
        "^GOPING-[A-Za-z0-9_-]{12}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly ApiClient _api;
    private readonly CancellationTokenSource _cts = new();
    private bool _busy;

    public LoginWindow(ApiClient api)
    {
        InitializeComponent();
        _api = api;
        Opened += (_, _) =>
        {
            TokenBox.Focus();
            RefreshThemeIcon();
        };
        Closing += (_, _) => _cts.Cancel();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_busy)
            {
                e.Handled = true;
                Close();
            }
        };
        TokenBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SignInWithTokenAsync();
            }
        };
        SignInButton.Click += async (_, _) => await SignInWithTokenAsync();
        GithubButton.Click += async (_, _) => await SignInWithGithubAsync();
    }

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Control? source = e.Source as Control;
        while (source is not null && source != this)
        {
            if (source is Button) return;
            source = source.Parent as Control;
        }
        BeginMoveDrag(e);
    }

    private void MinimizeButton_Click(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
        e.Handled = true;
    }

    private void CloseButton_Click(object? sender, RoutedEventArgs e)
    {
        Close();
        e.Handled = true;
    }

    private async Task SignInWithTokenAsync()
    {
        if (_busy) return;
        string token = TokenBox.Text?.Trim() ?? string.Empty;
        if (!TokenPattern.IsMatch(token))
        {
            SetStatus("The token must look like GOPING-XXXXXXXXXXXX.", true);
            TokenBox.Focus();
            return;
        }

        SetBusy(true, "Signing in…");
        try
        {
            AuthResult auth = await _api.LoginWithTokenAsync(token, _cts.Token);
            SessionStore.Save(new StoredSession(token, auth.RefreshToken));
            OpenMain(auth);
        }
        catch (OperationCanceledException) { }
        catch (ApiException ex) { SetStatus(ex.Message, true); }
        catch (Exception ex) { SetStatus(ex.Message, true); }
        finally { SetBusy(false); }
    }

    private async Task SignInWithGithubAsync()
    {
        if (_busy) return;
        SetBusy(true, "Opening GitHub…");
        try
        {
            GithubStart start = await _api.StartGithubAsync(_cts.Token);
            if (string.IsNullOrWhiteSpace(start.AuthorizeUrl) || string.IsNullOrWhiteSpace(start.State))
                throw new InvalidOperationException(
                    "Server returned an invalid GitHub sign-in response.");

            try
            {
                Process.Start(new ProcessStartInfo(start.AuthorizeUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Could not open the browser: " + ex.Message, ex);
            }

            SetStatus("Confirm the sign-in in your browser. Waiting…", false);
            while (DateTimeOffset.UtcNow < start.ExpiresAt)
            {
                await Task.Delay(1500, _cts.Token);
                GithubPoll poll = await _api.PollGithubAsync(start.State, _cts.Token);
                if (poll is not null
                    && string.Equals(poll.Status, "ready", StringComparison.OrdinalIgnoreCase)
                    && poll.Auth is not null)
                {
                    SessionStore.Save(new StoredSession(null, poll.Auth.RefreshToken));
                    OpenMain(poll.Auth);
                    return;
                }
            }
            SetStatus("GitHub sign-in timed out. Try again.", true);
        }
        catch (OperationCanceledException) { }
        catch (ApiException ex) { SetStatus(ex.Message, true); }
        catch (Exception ex)
        {
            CallLogger.Error("GitHub sign-in failed", ex);
            SetStatus(ex.Message, true);
        }
        finally { SetBusy(false); }
    }

    private async Task SignInWithTelegramAsync()
    {
        if (_busy) return;
        SetBusy(true, "Opening Telegram…");
        try
        {
            TelegramStart start = await _api.StartTelegramAsync(_cts.Token);
            if (string.IsNullOrWhiteSpace(start.Link) || string.IsNullOrWhiteSpace(start.State))
                throw new InvalidOperationException(
                    "Server returned an invalid Telegram sign-in response.");

            try
            {
                Process.Start(new ProcessStartInfo(start.Link) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Could not open Telegram: " + ex.Message, ex);
            }

            SetStatus("Press START in Telegram. Waiting…", false);
            while (DateTimeOffset.UtcNow < start.ExpiresAt)
            {
                await Task.Delay(1500, _cts.Token);
                TelegramPoll poll = await _api.PollTelegramAsync(start.State, _cts.Token);
                if (poll is not null
                    && string.Equals(poll.Status, "ready", StringComparison.OrdinalIgnoreCase)
                    && poll.Auth is not null)
                {
                    SessionStore.Save(new StoredSession(null, poll.Auth.RefreshToken));
                    OpenMain(poll.Auth);
                    return;
                }
            }
            SetStatus("Telegram sign-in timed out. Try again.", true);
        }
        catch (OperationCanceledException) { }
        catch (ApiException ex) { SetStatus(ex.Message, true); }
        catch (Exception ex)
        {
            CallLogger.Error("Telegram sign-in failed", ex);
            SetStatus(ex.Message, true);
        }
        finally { SetBusy(false); }
    }

    private void OpenMain(AuthResult auth)
    {
        _busy = false;
        ((App)Application.Current!).OpenMain(auth);
        Close();
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        GithubButton.IsEnabled = !busy;
        TelegramButton.IsEnabled = !busy;
        SignInButton.IsEnabled = !busy;
        TokenBox.IsEnabled = !busy;
        if (status is not null) SetStatus(status, false);
    }

    private void SetStatus(string message, bool isError)
    {
        StatusText.Text = message;
        bool dark = Application.Current?.RequestedThemeVariant
                    == global::Avalonia.Styling.ThemeVariant.Dark;
        StatusText.Foreground = new SolidColorBrush(isError
            ? Color.Parse(dark ? "#E87979" : "#C43C3C")
            : Color.Parse(dark ? "#9B9BA3" : "#6B6B74"));
    }

    // Placeholder: Telegram login is not wired to a backend yet.
    private void TelegramButton_Click(object? sender, RoutedEventArgs e)
        => _ = SignInWithTelegramAsync();

    private void ThemeToggleButton_Click(object? sender, RoutedEventArgs e)
    {
        bool dark = Application.Current?.RequestedThemeVariant
                    == global::Avalonia.Styling.ThemeVariant.Dark;
        App.ApplyTheme(!dark);
        AppSettings settings = AppSettingsStore.Load();
        settings.DarkTheme = !dark;
        AppSettingsStore.Save(settings);
        RefreshThemeIcon();
    }

    private void RefreshThemeIcon()
    {
        bool dark = Application.Current?.RequestedThemeVariant
                    == global::Avalonia.Styling.ThemeVariant.Dark;
        ThemeToggleIcon.Kind = dark
            ? Material.Icons.MaterialIconKind.WhiteBalanceSunny
            : Material.Icons.MaterialIconKind.WeatherNight;
    }
}
