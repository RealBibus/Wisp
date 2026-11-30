using Avalonia.Controls;

namespace GoPing.Services;

/// <summary>Adapts Avalonia's native WebView to the call engine bridge.</summary>
public sealed class AvaloniaCallWebView : ICallWebView
{
    private readonly NativeWebView _view;

    public AvaloniaCallWebView(NativeWebView view)
    {
        _view = view;
        _view.NavigationCompleted += (_, _) => NavigationCompleted?.Invoke();
        _view.WebMessageReceived += (_, e) => WebMessageReceived?.Invoke(e.Body ?? string.Empty);
    }

    public event Action<string>? WebMessageReceived;
    public event Action? NavigationCompleted;

    public Task<string?> InvokeScriptAsync(string script) => _view.InvokeScript(script);

    public void Navigate(Uri uri) => _view.Navigate(uri);
}
