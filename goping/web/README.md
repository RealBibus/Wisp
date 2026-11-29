# GoPing Web

Browser client for the GoPing server. React + TypeScript + Vite. The UI follows
the desktop Avalonia client's light palette and layout, with an optional dark theme
toggle in the title bar.

## Run

Node.js 20+ is required.

```bash
npm install
npm run dev
```

Open `http://localhost:5173`. For a production build:

```bash
npm run build
npm run preview
```

The build output is in `dist/`.

## Server

On the login screen, enter the address of your GoPing server and a token issued
by the admin, or continue with GitHub. The default is `http://localhost:8080`;
the previous public address is available as a preset. You can also open the app
with `?server=http://your-host:8080` to preselect a server. Saved servers are
kept in browser storage. The access/refresh token pair is also kept in browser
storage and refreshed automatically.

The server must allow the web origin via `CORS_ORIGINS` (defaults to `*`).

## Features

- Token and GitHub login, automatic token refresh, server switching.
- Chat list, unread counts, presence, typing indicators, favorites self-chat.
- Message history, send/edit/delete, reply, forward, pin bar, search for users.
- Photo/video/file uploads up to the server's 500 MB limit, with image
  compression (GIFs stay animated), full-window media preview, date separators.
- Voice messages with recording waveform, playback progress, drag/seek, speed
  up to x4 and a listened marker (state kept locally per message). The playback
  speed is global (one setting for all voice messages, like in Telegram).
- Emoji picker with Unicode emoji and **my pack**: import the desktop `emojiP`
  folder (or select its `image N.svg` files), and `:emoji_N:` stickers render as
  images in messages. The pack is stored locally in IndexedDB.
- Polls: create, vote, live updates over WebSocket.
- 1:1 audio/video calls and screen sharing via browser WebRTC, with signaling
  over the GoPing WebSocket.
- In-app notifications, profile/avatar settings, admin panel (tokens, logs,
  live limits).
