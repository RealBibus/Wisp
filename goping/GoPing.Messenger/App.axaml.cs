using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using GoPing.Avalonia;
using GoPing.Models;
using GoPing.Services;

namespace GoPing;

public partial class App : Application
{
    private ApiClient? _api;
    private Window? _current;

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
        AppLog.Info("GoPing starting (v" + UpdateService.CurrentVersion + ").");
        ApplyTheme(AppSettingsStore.Load().DarkTheme);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RestoreSessionAsync();
        }
    }

    private async Task RestoreSessionAsync()
    {
        var api = new ApiClient();
        _api = api;
        StoredSession? stored = SessionStore.Load();

        if (stored is not null)
        {
            try
            {
                AuthResult auth;
                if (!string.IsNullOrWhiteSpace(stored.ServerToken))
                {
                    auth = await api.LoginWithTokenAsync(stored.ServerToken);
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
        login.Show();
    }

    public void OpenMain(AuthResult auth)
    {
        var api = _api ??= new ApiClient();
        var main = new MainWindow(api, auth.User);
        _current = main;
        SetMainWindow(main);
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
        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
            lifetime.Shutdown();
    }

    public static void ApplyTheme(bool dark)
    {
        if (Current is null) return;
        Current.RequestedThemeVariant = dark
            ? global::Avalonia.Styling.ThemeVariant.Dark
            : global::Avalonia.Styling.ThemeVariant.Light;
    }
}
