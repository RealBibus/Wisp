# GoPing client

Cross-platform desktop client for GoPing, built with Avalonia 11 on .NET 10.

## Requirements

- .NET 10 SDK for building
- Windows 10/11, macOS or Linux with the native WebView runtime used by
  `Avalonia.Controls.WebView` (WebView2 on Windows, WebKitGTK/WPE on Linux,
  WebKit on macOS) for calls and voice messages

## Build and run

From the `goping` folder:

```powershell
dotnet build GoPing.Messenger/GoPing.Messenger.csproj
dotnet run --project GoPing.Messenger
```

Publish a self-contained build for any supported runtime identifier:

```powershell
dotnet publish GoPing.Messenger/GoPing.Messenger.csproj -c Release -r linux-x64 --self-contained
dotnet publish GoPing.Messenger/GoPing.Messenger.csproj -c Release -r osx-arm64 --self-contained
dotnet publish GoPing.Messenger/GoPing.Messenger.csproj -c Release -r win-x64 --self-contained
```

Without `GOPING_API_URL` the client falls back to `http://26.68.224.240:8080`. To use another server:

```powershell
$env:GOPING_API_URL = "http://192.168.1.10:8080"
dotnet run --project GoPing.Messenger
```

## Sign in

Use a `GOPING-...` server token or the GitHub button. GitHub login requires
`GITHUB_CLIENT_ID`, `GITHUB_CLIENT_SECRET` and the correct `GITHUB_CALLBACK_URL`
on the server (the callback URL points at the server, not the web SPA). The
first token login creates the user; later logins open the same account.

## Features

- 1:1 audio/video calls with WebRTC, call overlay, stats and speaking indicator
- Screen sharing with quality/FPS picker (native WebView `getDisplayMedia`)
- Voice messages with hold-to-record and waveform playback
- Chats with edit, reply, forward, pins, global search and polls
- Any file type can be attached; photos and videos show inline with previews
- Settings for theme, notifications, capture mode (Auto/WGC/GDI), servers,
  limits and cache clear; console panel shows logs only
- GitHub Releases updater with sha256 verification

## Data locations

- Session: `%LOCALAPPDATA%\GoPing\session.dat` on Windows (DPAPI-protected),
  `~/.local/share/GoPing/session.dat` on Linux, `~/Library/Application Support/GoPing/session.dat` on macOS
- Logs: the GoPing application data folder (`app-console.log`, `call.log`)
- Downloaded media: `Downloads/GoPing Desktop`

## Layout

```
App.axaml, App.axaml.cs        application theme and startup/session restore
Program.cs                     Avalonia entry point
Views/LoginWindow.axaml(.cs)   GitHub and token login
Avalonia/MainWindow.axaml(.cs) chats, calls, settings and console
Avalonia/MainViewModel.cs      bindings and UI state
Assets/call/                   WebView call page
Assets/voice/                  WebView voice recorder
Assets/media/                  WebView video player for previews
Services/ApiClient.cs          REST calls
Services/RealtimeClient.cs     WebSocket events
Services/CallService.cs        WebRTC call bridge
```
