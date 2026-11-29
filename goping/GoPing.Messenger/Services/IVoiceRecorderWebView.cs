namespace GoPing.Services;

/// <summary>Minimal WebView surface needed by the in-app voice recorder and player.</summary>
public interface IVoiceRecorderWebView
{
    event Action<string>? WebMessageReceived;

    event Action? NavigationCompleted;

    Task<string?> InvokeScriptAsync(string script);

    void Navigate(Uri uri);
}
