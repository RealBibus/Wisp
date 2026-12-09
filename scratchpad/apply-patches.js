const fs = require('fs');
const path = require('path');
const root = 'wisp';

function patch(rel, pairs) {
  const f = path.join(root, rel);
  let s = fs.readFileSync(f, 'utf8');
  for (const [a, b] of pairs) {
    if (!s.includes(a)) { console.error('MISS', rel, '::', a.slice(0, 60)); process.exitCode = 1; continue; }
    s = s.replace(a, b);
  }
  fs.writeFileSync(f, s);
}

patch('Wisp.Messenger/Wisp.Messenger.csproj', [
  ['    <ApplicationManifest>app.manifest</ApplicationManifest>',
   '    <ApplicationManifest>app.manifest</ApplicationManifest>\n    <ApplicationIcon>Assets\\app-icon.ico</ApplicationIcon>'],
  ['    <AvaloniaResource Include="Assets\\hero\\**\\*" />',
   '    <AvaloniaResource Include="Assets\\hero\\**\\*" />\n    <AvaloniaResource Include="Assets\\app-icon.ico" />'],
]);

patch('Wisp.Messenger/App.axaml', [
  ['</Application>',
`    <TrayIcon.Icons>
        <TrayIcons>
            <TrayIcon Icon="avares://Wisp/Assets/app-icon.ico" ToolTipText="Wisp" Clicked="OnTrayIconClicked">
                <TrayIcon.Menu>
                    <NativeMenu>
                        <NativeMenuItem Header="Открыть Wisp" Click="OnTrayOpenClick" />
                        <NativeMenuItemSeparator />
                        <NativeMenuItem Header="Выйти из Wisp" Click="OnTrayExitClick" />
                    </NativeMenu>
                </TrayIcon.Menu>
            </TrayIcon>
        </TrayIcons>
    </TrayIcon.Icons>
</Application>`],
]);

patch('Wisp.Messenger/App.axaml.cs', [
  ['    private ApiClient? _api;\n    private Window? _current;\n',
   '    private ApiClient? _api;\n    private Window? _current;\n    private static bool _exitRequested;\n    private static readonly HashSet<Window> RealCloseAllowed = new();\n'],
  ['    public static void Shutdown()\n    {\n        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)\n            lifetime.Shutdown();\n    }',
`    public static void Shutdown()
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

    private void OnTrayExitClick(object? sender, EventArgs e) => Shutdown();`],
  ['        var login = new LoginWindow(api);\n        _current = login;\n        SetMainWindow(login);\n        login.Show();',
   '        var login = new LoginWindow(api);\n        _current = login;\n        SetMainWindow(login);\n        EnableCloseToTray(login);\n        login.Show();'],
  ['        var main = new MainWindow(api, auth.User);\n        _current = main;\n        SetMainWindow(main);\n        main.Show();',
   '        var main = new MainWindow(api, auth.User);\n        _current = main;\n        SetMainWindow(main);\n        EnableCloseToTray(main);\n        main.Show();'],
]);

patch('Wisp.Messenger/Avalonia/MainWindow.axaml', [
  ['        Title="Wisp"\n        Width="980"', '        Title="Wisp"\n        Icon="/Assets/app-icon.ico"\n        Width="980"'],
  ['<CheckBox Content="Dark theme" IsChecked="{Binding DarkTheme, Mode=OneWay}"\n                                              Click="ThemeCheckbox_Click" />',
   '<CheckBox Content="Dark theme" IsChecked="{Binding DarkTheme, Mode=OneWay}"\n                                              Click="ThemeCheckbox_Click" />\n                                    <CheckBox Content="Launch Wisp when Windows starts" IsChecked="{Binding LaunchOnStartup}" />'],
]);

patch('Wisp.Messenger/Views/LoginWindow.axaml', [
  ['        Title="Wisp"\n        Width="440"', '        Title="Wisp"\n        Icon="/Assets/app-icon.ico"\n        Width="440"'],
]);

patch('Wisp.Messenger/Views/LoginWindow.axaml.cs', [
  ['        _busy = false;\n        ((App)Application.Current!).OpenMain(auth);\n        Close();',
   '        _busy = false;\n        App.AllowRealClose(this);\n        ((App)Application.Current!).OpenMain(auth);\n        Close();'],
]);

patch('Wisp.Messenger/Avalonia/MainWindow.axaml.cs', [
  ['    public void CloseWindowFromViewModel()\n        => Close();',
   '    public void CloseWindowFromViewModel()\n    {\n        App.AllowRealClose(this);\n        Close();\n    }'],
]);

patch('Wisp.Messenger/Services/AppSettings.cs', [
  ['    public bool UseBetaUpdates { get; set; }',
   '    public bool UseBetaUpdates { get; set; }\n    public bool LaunchOnStartup { get; set; }'],
]);

patch('Wisp.Messenger/Avalonia/MainViewModel.cs', [
  ['    public bool UseBetaUpdates',
`    public bool LaunchOnStartup
    {
        get => _settings.LaunchOnStartup;
        set
        {
            if (value == _settings.LaunchOnStartup) return;
            _settings.LaunchOnStartup = value;
            AppSettingsStore.Save(_settings);
            OnPropertyChanged();
            SetWindowsAutostart(value);
        }
    }

    private static void SetWindowsAutostart(bool enabled)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\\Microsoft\\Windows\\CurrentVersion\\Run", writable: true);
            if (key is null) return;
            if (enabled && Environment.ProcessPath is not null)
                key.SetValue("Wisp", "\\"" + Environment.ProcessPath + "\\"");
            else
                key.DeleteValue("Wisp", throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("LaunchOnStartup: " + ex.Message);
        }
    }

    public bool UseBetaUpdates`],
]);

patch('web/index.html', [
  ['    <meta name="theme-color" content="#ffffff" />',
   '    <meta name="theme-color" content="#0c0c0e" />\n    <link rel="icon" href="/favicon.ico" sizes="48x48" />\n    <link rel="icon" type="image/png" sizes="192x192" href="/icon-192.png" />\n    <link rel="apple-touch-icon" href="/apple-touch-icon.png" />'],
]);

patch('web/src/App.tsx', [
  ['<span className="wpf-logo-tile">G</span>', '<img className="wpf-logo-img" src="/logo.png" alt="Wisp" />'],
]);

patch('web/src/styles.css', [
  ['.wpf-logo-tile { width: 20px; height: 20px; display: grid; place-items: center; border-radius: 6px; background: var(--accent); color: #fff; font-size: 11px; font-weight: 700; }',
   '.wpf-logo-img { width: 20px; height: 20px; object-fit: contain; }'],
]);

console.log('PATCHES DONE');
