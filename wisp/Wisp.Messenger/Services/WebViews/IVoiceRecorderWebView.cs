namespace Wisp.Services;


public interface IVoiceRecorderWebView
{
    event Action<string>? WebMessageReceived;

    event Action? NavigationCompleted;

    Task<string?> InvokeScriptAsync(string script);

    void Navigate(Uri uri);
}
