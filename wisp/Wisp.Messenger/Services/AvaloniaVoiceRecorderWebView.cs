using Avalonia.Controls;

namespace Wisp.Services;


public sealed class AvaloniaVoiceRecorderWebView : IVoiceRecorderWebView
{
    private readonly NativeWebView _view;

    public AvaloniaVoiceRecorderWebView(NativeWebView view)
    {
        _view = view;
        _view.WebMessageReceived += (_, e) => WebMessageReceived?.Invoke(e.Body ?? string.Empty);
        _view.NavigationCompleted += (_, _) => NavigationCompleted?.Invoke();
    }

    public event Action<string>? WebMessageReceived;

    public event Action? NavigationCompleted;

    public Task<string?> InvokeScriptAsync(string script) => _view.InvokeScript(script);

    public void Navigate(Uri uri) => _view.Navigate(uri);
}
