# Changelog — Wisp

History based on the repository git log through HEAD `c0b1615` (2026-12-16, “call ui updated”). The “Uncommitted work” section describes changes in the working tree that are not yet committed.

## Wisp 1.2 Beta (1.2.1-beta.1)

- The beta channel is explicit in the release metadata and application logs.
- Custom .NET Windows installer with the release ZIP embedded; Inno Setup is no longer used.
- OTA ZIP bundles for Wisp and legacy GoPing clients, with SHA-256 checksums.
- GoPing migration: compatibility executable, automatic launch of `Wisp.exe`, and migration of settings and the saved session.

## Releases (git tags)

| Release | Tag / commit | Date |
|---|---|---|
| 1.0 | `c6b3508` | 2026-11-22 |
| 1.0.1 | `f6c8217` | 2026-11-24 |
| 1.0.2 | `8fc23de` | 2026-11-24 |
| 1.2.0 | `dda1dce`, `95e2b72` | 2026-12-09 |

## Committed history (through HEAD `c0b1615`)

### GoPing → Wisp rebranding

Commits `5638a35`, `e86c86f`, `910654c` (“no goping, yes wisp”, 2026-12-09):

- Renamed the `goping/` directory to `wisp/` and the Java package from `com.goping` to `com.wisp`;
- Removed old build artifacts and the database (`e86c86f`);
- Added new branding assets: `branding/wisp-icon.png`, `wisp-icon-transparent.png`, and `wisp-tile.png`;
- Updated README, `.gitignore`, and `docs/API.md`.

### Release 1.2.0

Commits `dda1dce`, `95e2b72` (2026-12-09):

- Voice transcription with Whisper and Vosk models on the server;
- `TELEGRAM_PROXY` environment variable for the Telegram Bot API;
- Desktop and web client polish;
- Default server `http://26.68.224.240:8080` (`WISP_API_URL` in the desktop app).

Also in the 1.2 branch: `88e29e9`, `bbdf4f8` (moved the desktop app to Avalonia and restored updater/voice parity), `2eeb432`, `952dc3c`.

### Ignis encryption (BETA)

Commit `e417ed6` (2026-12-11) introduced the new Ignis encryption engine:

- At rest: MasterKey → UserKEK → ChatKey hierarchy; messages are sealed with XChaCha20-Poly1305 (`ign1:`);
- Ignis Cloud: end-to-end encryption of the REST channel (`ign2:` envelopes, key derived from the Noise WebSocket handshake);
- E2EE secret chats: client ratchet envelopes `ignis-v1` (X25519 + XWing/ML-KEM-768);
- The legacy `GOST34.12-2015/KUZNYECHIK/CTR` layer is retained only for reading old records.

### Calls and UI

Commits `f6284a0`, `d5bcaf6`, `b3ed7d6`, `c0b1615` (2026-12-12 – 2026-12-16):

- Compact call panels and a call bar instead of a full-screen header;
- Call information popout with tabs and a compact ping/security-key panel;
- Automatic startup of the local call for outgoing calls;
- Updated API documentation and README screenshots.

Earlier history: WebRTC calls with safety numbers (SHA3-256 of the DTLS fingerprint) and restored call controls (`7b7f012`).

### Desktop and web

- `7e8a4f3` (2026-11-29): replaced the WPF desktop client with a cross-platform Avalonia UI; `53b8feb` and `bbdf4f8` continued with chat, profile, icon, avatar, updater, and voice parity polish.
- `4ef8671` (2026-11-29): added the GoPing web client and hardened calls, media, and server limits. Full breakdown below.
- `eb16367` added the web UI.
- `dd4bdd1` (2026-12-09): started serving the web client from the server root.

#### Commit `4ef8671` — full breakdown

- Full hash: `4ef8671c2798b3968b4fc450e3e888dbc843f1b7`
- Commit message: “Add GoPing web client and harden calls, media, and server limits”
- Date: 2026-11-29
- Scope: 63 files changed, 8162 insertions(+), 426 deletions(-)

##### Desktop and shared client

- **M** `goping/GoPing.Messenger/App.xaml` — +2/−2
- **M** `goping/GoPing.Messenger/Assets/call/call.html` — +13/−0
- **M** `goping/GoPing.Messenger/Assets/call/call.js` — +40/−0
- **M** `goping/GoPing.Messenger/Assets/voice/recorder.js` — +94/−0
- **M** `goping/GoPing.Messenger/MainWindow.Features.cs` — +405/−76
- **M** `goping/GoPing.Messenger/MainWindow.xaml` — +141/−53
- **M** `goping/GoPing.Messenger/MainWindow.xaml.cs` — +569/−171
- **M** `goping/GoPing.Messenger/Models/ApiModels.cs` — +1/−1
- **M** `goping/GoPing.Messenger/README.md` — +3/−1
- **M** `goping/GoPing.Messenger/Services/ApiClient.cs` — +2/−1
- **M** `goping/GoPing.Messenger/Services/AppSettings.cs` — +3/−1
- **M** `goping/GoPing.Messenger/Services/CallService.cs` — +76/−9
- **M** `goping/GoPing.Messenger/Services/MediaCompressionService.cs` — +58/−60
- **A** `goping/GoPing.Messenger/Services/MediaImageService.cs` — +271/−0
- **M** `goping/GoPing.Messenger/Services/MediaUploadService.cs` — +18/−15
- **M** `goping/GoPing.Messenger/Services/NotificationService.cs` — +4/−1
- **A** `goping/GoPing.Messenger/Services/VoiceAudioCache.cs` — +47/−0
- **M** `goping/GoPing.Messenger/Services/WgcScreenCapturer.cs` — +5/−2

##### Server

- **M** `goping/server/.env.example` — +3/−1
- **M** `goping/server/README.md` — +4/−2
- **M** `goping/server/src/main/java/com/goping/config/AppProperties.java` — +1/−1
- **M** `goping/server/src/main/java/com/goping/config/WebConfig.java` — +28/−0
- **M** `goping/server/src/main/java/com/goping/config/WebSocketConfig.java` — +5/−2
- **M** `goping/server/src/main/java/com/goping/db/DatabaseMigrator.java` — +60/−8
- **M** `goping/server/src/main/java/com/goping/realtime/CallSignalingService.java` — +7/−4
- **M** `goping/server/src/main/java/com/goping/web/GlobalExceptionHandler.java` — +20/−3
- **M** `goping/server/src/main/java/com/goping/web/filter/RateLimitFilter.java` — +9/−3
- **M** `goping/server/src/main/resources/application.yml` — +5/−4
- **M** `goping/server/src/test/java/com/goping/ApiIntegrationTest.java` — +8/−1
- **A** `goping/server/src/test/java/com/goping/web/GlobalExceptionHandlerTest.java` — +63/−0
- **A** `goping/server/src/test/java/com/goping/web/filter/RateLimitFilterTest.java` — +81/−0

##### New web client

- **A** `goping/web/.gitignore` — +5/−0
- **A** `goping/web/README.md` — +53/−0
- **A** `goping/web/index.html` — +13/−0
- **A** `goping/web/package-lock.json` — +1747/−0
- **A** `goping/web/package.json` — +22/−0
- **A** `goping/web/src/App.tsx` — +834/−0
- **A** `goping/web/src/api.ts` — +448/−0
- **A** `goping/web/src/calls.ts` — +394/−0
- **A** `goping/web/src/components/AdminPanel.tsx` — +143/−0
- **A** `goping/web/src/components/CallOverlay.tsx` — +76/−0
- **A** `goping/web/src/components/EmojiPicker.tsx` — +127/−0
- **A** `goping/web/src/components/Icon.tsx` — +80/−0
- **A** `goping/web/src/components/LoginScreen.tsx` — +184/−0
- **A** `goping/web/src/components/MediaMessage.tsx` — +43/−0
- **A** `goping/web/src/components/MediaPreview.tsx` — +39/−0
- **A** `goping/web/src/components/MessageView.tsx` — +88/−0
- **A** `goping/web/src/components/PollComposer.tsx` — +86/−0
- **A** `goping/web/src/components/PollMessage.tsx` — +74/−0
- **A** `goping/web/src/components/ProfilePanel.tsx` — +90/−0
- **A** `goping/web/src/components/RichText.tsx` — +59/−0
- **A** `goping/web/src/components/VoiceMessage.tsx` — +164/−0
- **A** `goping/web/src/components/VoiceRecorder.tsx` — +161/−0
- **A** `goping/web/src/main.tsx` — +13/−0
- **A** `goping/web/src/stickers.ts` — +201/−0
- **A** `goping/web/src/styles.css` — +546/−0
- **A** `goping/web/src/types.ts` — +165/−0
- **A** `goping/web/src/utils.ts` — +199/−0
- **A** `goping/web/tsconfig.app.json` — +21/−0
- **A** `goping/web/tsconfig.json` — +7/−0
- **A** `goping/web/tsconfig.node.json` — +15/−0
- **A** `goping/web/vite.config.ts` — +13/−0

##### Documentation and other

- **M** `docs/API.md` — +6/−4

### Early releases 1.0 – 1.0.2

- `d29200c` (2026-11-20): initial commit.
- 1.0: `3686015`, `698dfa2`, `c6b3508` (tag 1.0).
- 1.0.1: `21c316f`, `f6c8217` (tag 1.0.1), `8d4c641`.
- 1.0.2: `8fc23de` (tag 1.0.2), `148e403`.

## Uncommitted work (working tree, not yet committed)

The following features are present in the working tree but are not in the git history through `c0b1615`:

- **Bot platform**: user bots (`UserBot`, `UserBotService`, `BotApiService`, `BotController`, `BotApiController`, `BotCallbackController`); built-in bots `wisp_official` (security login notifications) and `wisp_test` (greeting, time, and real Open-Meteo weather); migrations `V21`–`V23` and `V26`.
- **Wallgen**: shared wallpaper API (`Wallpaper`, `WallpaperService`, `WallpaperController`, migration `V25__wallpapers.sql`) and desktop Wallgen assets (`wisp/Wisp.Messenger/Assets/wallgen/`).
- **Sessions and profile**: migration `V20__sessions_and_profile.sql`, `SessionService`/`SessionController`, `ProfileController`, and the `birthDate`/`showBirthDate` fields.
- **Telegram widget login**: `TelegramWidgetService`.
- **GOST cloud-message encryption**: `GostKuznyechik.java` and `MessageCipher.java`; Kuznyechik CTR + HMAC-SHA-256 for new cloud messages. Ignis secret-chat envelopes retain ChatKey/XChaCha20-Poly1305. The API returns cloud messages as `plain` so clients do not hide them as unsupported.
- **Admin panel and services**: migration V27, global toggles for Telegram/GitHub/token login, message and media sending, profile editing, bot creation, and Wallgen; administrator role management and a `dev` account with `is_admin`.
- **In-app beta banner**: shown only after login inside the main window and contains the full changelog.
- **Other**: Python SDK `wisp/bots` (oriented toward the Telegram Bot API), `wisp/mobile/`, and the web panels `ServicesPanel.tsx` and `TelegramLogin.tsx`.
- Many server, desktop, and web files were changed; `docs/API.md` was also updated in the working tree.
