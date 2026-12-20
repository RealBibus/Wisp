# Wisp Android (mobile)

Native Android client for the Wisp messenger. Kotlin + Jetpack Compose + Material3.

## Features (current scaffold)

- **Login screen** — server URL + server token (`WISP-...`)
- **Chat list** — chats with unread badges, avatars, online status
- **Chat screen** — message list + input field (placeholder bubbles)
- **Profile screen** — user info, server URL, sign out
- **Navigation** — Jetpack Navigation Compose
- **API client** — Retrofit + OkHttp, Bearer token auth, base URL configurable
- **Session persistence** — DataStore (base URL, tokens, user info)
- **Theme** — dark/light palette matching the Wisp desktop client

## Requirements

- Android Studio Hedgehog or newer
- Android SDK 34
- JDK 17
- minSdk 26 (Android 8.0)

## Opening in Android Studio

1. Open Android Studio
2. **File → Open** → select the `wisp/mobile` directory
3. Wait for Gradle sync to complete
4. Run on emulator or device (API 26+)

Or from command line:

```bash
cd wisp/mobile
./gradlew assembleDebug   # Linux/macOS
gradlew.bat assembleDebug # Windows
```

APK will be at `app/build/outputs/apk/debug/app-debug.apk`.

## Server URL setup

The app connects to your Wisp server (see `wisp/server`).

1. Start the server: `cd wisp/server && .\mvnw.cmd spring-boot:run`
   (listens on `http://localhost:8080` by default)
2. In the Android app, on the login screen:
   - **Emulator**: use `http://10.0.2.2:8080` (maps to host machine localhost)
   - **Physical device**: use your machine's LAN IP, e.g. `http://192.168.1.100:8080`
3. Enter a server token (`WISP-...`) obtained from your server admin
4. Tap **Sign in**

The base URL is saved and pre-filled on next launch.

## Project structure

```
wisp/mobile/
├── settings.gradle.kts          # Gradle Kotlin DSL root
├── build.gradle.kts             # Root build (plugin versions)
├── gradle.properties
├── gradle/wrapper/
└── app/
    ├── build.gradle.kts         # App module (Compose, Retrofit, Navigation)
    └── src/main/
        ├── AndroidManifest.xml
        ├── java/com/wisp/messenger/
        │   ├── MainActivity.kt          # Entry point
        │   ├── api/
        │   │   ├── WispApiService.kt    # Retrofit interface
        │   │   ├── WispApiClient.kt     # API client (auth, base URL)
        │   │   └── models/WispModels.kt # DTOs matching docs/API.md
        │   ├── ui/
        │   │   ├── theme/               # Color.kt, Type.kt, Theme.kt
        │   │   ├── components/          # Cards, avatars, list items
        │   │   ├── navigation/          # NavHost + routes
        │   │   └── screens/
        │   │       ├── login/           # LoginScreen.kt
        │   │       ├── chats/           # ChatListScreen.kt
        │   │       ├── chat/            # ChatScreen.kt
        │   │       └── profile/         # ProfileScreen.kt
        │   └── util/
        │       └── SessionManager.kt    # DataStore session persistence
        └── res/                         # Strings, themes, icons
```

## API contract

Matches `docs/API.md`. Key endpoints implemented:

| Endpoint | Method | Description |
|---|---|---|
| `/api/v1/auth/token` | POST | Login with server token |
| `/api/v1/auth/refresh` | POST | Refresh access token |
| `/api/v1/auth/logout` | POST | Logout |
| `/api/v1/users/me` | GET | Current user |
| `/api/v1/chats` | GET | List chats |
| `/api/v1/chats/{id}/messages` | GET | List messages |
| `/api/v1/chats/{id}/messages` | POST | Send message |
| `/api/v1/chats/{id}/read` | POST | Mark as read |
| `/healthz` | GET | Health check |

## Next steps (not implemented yet)

- WebSocket realtime (`/api/v1/ws`)
- Image/voice/file messages
- Calls (WebRTC)
- GitHub / Telegram OAuth login
- Ignis E2EE for secret chats
- Push notifications

## Design

Palette and shapes match the Wisp desktop client (`wisp/Wisp.Messenger/App.axaml`):

- Rounded cards (12dp), rounded inputs (medium shape)
- Dark theme: `#0C0C0E` background, `#141417` surface, `#5B9A74` accent
- Light theme: `#F7F7F8` background, `#FFFFFF` surface, `#3F7A5C` accent
