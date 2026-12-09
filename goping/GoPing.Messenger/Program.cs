using System.Threading;
using Avalonia;

namespace GoPing;

internal static class Program
{
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    public static void Main(string[] args)
    {
        // Dev mode: GOPING_ALLOW_MULTI=1 lifts the single-instance lock.
        bool devMulti = Environment.GetEnvironmentVariable("GOPING_ALLOW_MULTI") == "1";
        if (!devMulti && !AcquireSingleInstance())
        {
            // No plate here — the RUNNING instance shows a toast and comes to
            // the front (see App.StartActivateWatcher).
            App.SignalExistingWindow();
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

        _singleInstanceMutex?.ReleaseMutex();
    }

    /// <summary>
    /// Only one GoPing at a time: a duplicate launch would fight over
    /// settings.json / the log file and re-trigger the second-window binding
    /// hang. Update/restart flows relaunch the exe before the old process
    /// exits, so the mutex wait is generous before giving up.
    /// </summary>
    private static bool AcquireSingleInstance()
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            // The event must exist before a duplicate launch looks for it.
            _ = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\GoPing.ActivateWindow", out _);
            _singleInstanceMutex = new Mutex(true, @"Local\GoPing.SingleInstance", out bool createdNew);
            if (createdNew) return true;
            for (int i = 0; i < 12; i++) // up to ~3s — enough for restart/update relaunch
            {
                try
                {
                    if (_singleInstanceMutex.WaitOne(250, false)) return true;
                }
                catch (AbandonedMutexException)
                {
                    return true;
                }
            }
            return false;
        }
        catch
        {
            // Single-instance is best-effort: any failure must not block the app.
            return true;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
