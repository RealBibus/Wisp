using System.Threading;
using Avalonia;

namespace Wisp;

internal static class Program
{
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    public static void Main(string[] args)
    {
        Wisp.Services.LegacyMigration.MigrateFromGoPing();
        if (Wisp.Services.LegacyMigration.RestartGoPingAsWispIfNeeded()) return;

        // Dev-режим: WISP_ALLOW_MULTI=1 снимает одиночный инстанс.
        bool devMulti = Environment.GetEnvironmentVariable("WISP_ALLOW_MULTI") == "1";
        if (!devMulti && !AcquireSingleInstance())
        {
            // Второй запуск просто выводит уже открытое окно вперёд.
            App.SignalExistingWindow();
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

        _singleInstanceMutex?.ReleaseMutex();
    }

    // Одиночный инстанс: два Wisp дрались бы за settings.json и лог-файл.
    // При обновлении новый exe стартует раньше, чем старый процесс умрёт,
    // поэтому ждём мьютекс до ~3 секунд, а не падаем сразу.
    private static bool AcquireSingleInstance()
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            _ = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Wisp.ActivateWindow", out _);
            _singleInstanceMutex = new Mutex(true, @"Local\Wisp.SingleInstance", out bool createdNew);
            if (createdNew) return true;
            for (int i = 0; i < 12; i++)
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
            // Одиночный инстанс best-effort: любая ошибка не должна блокировать запуск.
            return true;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
