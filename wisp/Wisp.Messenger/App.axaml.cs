using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Wisp.Avalonia;
using Wisp.Models;
using Wisp.Services;

namespace Wisp;

public partial class App : Application
{
    private ApiClient? _api;
    private Window? _current;
    private static bool _exitRequested;
    private static readonly HashSet<Window> RealCloseAllowed = new();

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AppLog.Error("Unhandled exception: " + e.ExceptionObject);
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            AppLog.Error("Unhandled exception: " + e.Exception);
            e.Handled = true;
        };
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        AppLog.Info(UpdateService.ReleaseDisplayName + " (" + UpdateService.CurrentVersion +
                    ", channel: " + UpdateService.ReleaseChannel + ").");


        AudioSessionKeeper.Start();
        ApplyTheme(AppSettingsStore.Load().DarkTheme);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            StartActivateWatcher();
            _ = RestoreSessionAsync();
        }
    }


    private const string ActivateEventName = @"Local\Wisp.ActivateWindow";

    public static void SignalExistingWindow()
    {
        try
        {
            using EventWaitHandle evt = EventWaitHandle.OpenExisting(ActivateEventName);
            evt.Set();
        }
        catch
        {

        }
    }

    private void StartActivateWatcher()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            EventWaitHandle evt = EventWaitHandle.OpenExisting(ActivateEventName);
            new Thread(() =>
            {
                while (evt.WaitOne())
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        Window? window = _current
                            ?? (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
                        if (window is null) return;
                        window.Show();
                        window.WindowState = WindowState.Normal;
                        window.Activate();

                        Services.NotificationService.Show(
                            "Wisp уже запущен",
                            "Второй экземпляр закрыт — это окно уже активно.\nДля двух аккаунтов: WISP_ALLOW_MULTI=1",
                            null, TimeSpan.FromSeconds(6), toastIcon: "Message");
                    });
                }
            })
            { IsBackground = true, Name = "Wisp.ActivateWatcher" }.Start();
        }
        catch
        {


        }
    }

    private async Task RestoreSessionAsync()
    {
        AppLog.Info("restore: begin");
        var api = new ApiClient();
        _api = api;
        StoredSession? stored = SessionStore.Load();
        AppLog.Info("restore: session " + (stored is null ? "missing" : "present") + " (serverToken=" +
                    (stored?.ServerToken is { Length: > 0 } ? "yes" : "no") + ", refresh=" +
                    (stored?.RefreshToken is { Length: > 0 } ? "yes" : "no") + ")");

        if (stored is not null)
        {
            try
            {
                AuthResult auth;
                if (!string.IsNullOrWhiteSpace(stored.ServerToken))
                {
                    AppLog.Info("restore: token login…");
                    auth = await api.LoginWithTokenAsync(stored.ServerToken);
                    AppLog.Info("restore: token login ok");
                    SessionStore.Save(new StoredSession(stored.ServerToken, auth.RefreshToken));
                }
                else if (!string.IsNullOrWhiteSpace(stored.RefreshToken))
                {
                    api.UseRefreshToken(stored.RefreshToken);
                    auth = await api.RefreshAsync();
                    SessionStore.Save(new StoredSession(null, auth.RefreshToken));
                }
                else
                {
                    throw new ApiException("EMPTY_SESSION", "Saved session is empty.");
                }

                await Dispatcher.UIThread.InvokeAsync(() => OpenMain(auth));


                if (Environment.GetEnvironmentVariable("WISP_TEST_RELOGIN") == "1")
                {
                    AppLog.Info("TEST: relogin hook armed (5s).");
                    await Task.Delay(5000);
                    await Dispatcher.UIThread.InvokeAsync(OpenLogin);
                }
                return;
            }
            catch (ApiException ex) when (ex.Code is "UNAUTHORIZED" or "INVALID_REFRESH_TOKEN"
                                              or "INVALID_TOKEN" or "EMPTY_SESSION")
            {
                AppLog.Warn("Saved session rejected (" + ex.Code + "). Sign in again.");
                SessionStore.Clear();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Could not restore saved session: " + ex.Message
                            + " — server may be offline.");
            }
        }

        await Dispatcher.UIThread.InvokeAsync(OpenLogin);
    }

    public void OpenLogin()
    {
        var api = _api ??= new ApiClient();
        var login = new LoginWindow(api);
        _current = login;
        SetMainWindow(login);
        EnableCloseToTray(login);
        login.Show();
        AppLog.Info("Login window opened.");
    }

    public void OpenMain(AuthResult auth)
    {
        var api = _api ??= new ApiClient();
        var main = new MainWindow(api, auth.User);
        _current = main;
        SetMainWindow(main);
        EnableCloseToTray(main);
        main.Show();
        _current = null;
    }

    private void SetMainWindow(Window window)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
            lifetime.MainWindow = window;
    }

    public static void Shutdown()
    {
        _exitRequested = true;
        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
            lifetime.Shutdown();
    }

    // Как в Discord: крестик и Alt+F4 прячут окно в трей, выход — через меню трея.
    public static void EnableCloseToTray(Window window)
    {
        window.Closing += (_, e) =>
        {
            if (_exitRequested || RealCloseAllowed.Remove(window)) return;
            e.Cancel = true;
            window.Hide();
        };
    }

    public static void AllowRealClose(Window window) => RealCloseAllowed.Add(window);

    private void ShowWindowFromTray()
    {
        Window? window = _current
            ?? (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (window is null) return;
        window.Show();
        window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private void OnTrayIconClicked(object? sender, EventArgs e) => ShowWindowFromTray();

    private void OnTrayOpenClick(object? sender, EventArgs e) => ShowWindowFromTray();

    private void OnTrayExitClick(object? sender, EventArgs e) => Shutdown();

    public static void ApplyTheme(bool dark)
    {
        if (Current is null) return;
        Current.RequestedThemeVariant = dark
            ? global::Avalonia.Styling.ThemeVariant.Dark
            : global::Avalonia.Styling.ThemeVariant.Light;
    }
}
