# Wisp API

Contract for Wisp clients and forks. Covers REST, WebSocket, encryption (Ignis) and server configuration. Matches server `wisp/server`, desktop `wisp/Wisp.Messenger` and web `wisp/web` as of v1.2.

- Base URL: `http://<host>:8080` (configurable).
- IDs are UUID strings. Timestamps use ISO-8601, for example `2026-05-23T12:00:00Z`.
- Authenticate with `Authorization: Bearer <accessToken>` on `/api/v1/**`, except the public paths listed below.
- Errors use one envelope:

```json
{ "error": { "code": "VALIDATION_ERROR", "message": "...", "details": { "text": "..." }, "requestId": "..." } }
```

Error codes include `UNAUTHORIZED`, `INVALID_SERVER_TOKEN`, `INVALID_REFRESH_TOKEN`, `NOT_FOUND`, `INVALID_ID`, `VALIDATION_ERROR`, `USERNAME_TAKEN` (409), `FORBIDDEN`, `DELETE_OTHERS_DISABLED` (403), `INVALID_PIN_SCOPE`, `MESSAGE_DAMAGED`, `AVATAR_TOO_LARGE` and `VOICE_TOO_LARGE` (413), `UNSUPPORTED_MEDIA_TYPE` (415), `INVALID_VOICE`, `RATE_LIMITED` (429 with `Retry-After`), `ADMIN_DISABLED` (503), `ADMIN_UNAUTHORIZED`, `GITHUB_NOT_CONFIGURED` (503), `GITHUB_AUTH_FAILED` (401), `GITHUB_STATE_EXPIRED` (410), `GITHUB_ALREADY_LINKED` (409), `IGNIS_NOT_ALLOWED` and `IGNIS_FORWARD` (400, section 9) and `DB_UNAVAILABLE` (503). Every response has `X-Request-ID`.

## 1. Authentication

There are no passwords or registration. Use a server token, GitHub OAuth or Telegram.

### POST `/api/v1/auth/token` (public)

```json
{ "token": "WISP-XXXXXXXXXXXX" }
```

The admin issues tokens (section 10). The first login activates the token and creates user `ping_xxxxxxxx` with nickname `Ping XXXX`. Later logins with the same token open the same account.

### POST `/api/v1/auth/refresh` (public)

```json
{ "refreshToken": "..." }
```

Each refresh returns a new token pair and revokes the old refresh token. Reusing a revoked refresh token revokes all sessions of that user.

### POST `/api/v1/auth/logout` (public)

```json
{ "refreshToken": "..." }
```

Returns `204` and revokes the session.

### AuthResponse

```json
{
  "user": { "id": "...", "username": "...", "nickname": "...", "bio": "...",
            "avatarUrl": "...", "createdAt": "...", "updatedAt": "...",
            "online": true, "lastSeenAt": "..." },
  "tokenType": "Bearer",
  "accessToken": "<JWT>",
  "refreshToken": "<opaque>",
  "expiresIn": 900,
  "expiresAt": "2026-05-23T12:15:00Z"
}
```

Access tokens are HS256 JWTs signed with `JWT_SECRET`. Claims include `sub`, `token_use: "access"`, `iss`, `iat`, `nbf`, `exp` and `jti`. Default lifetime is 15 minutes (`ACCESS_TOKEN_TTL`). The same token is used for WebSocket. Refresh tokens are 32 random bytes in Base64URL. Only their SHA-256 hash is stored. Default lifetime is 30 days (`REFRESH_TOKEN_TTL`).

### GitHub OAuth

The client never sees the OAuth code.

| Method | Path | Description |
|---|---|---|
| GET | `/api/v1/auth/github/start` | Returns `authorizeUrl`, `state`, `expiresAt`. State lives 10 minutes. Returns 503 `GITHUB_NOT_CONFIGURED` when OAuth is not set up. |
| GET | `/api/v1/auth/github/callback?code&state` | Browser redirect target. The server exchanges the code, loads the profile and returns an HTML page. No tokens are returned here. |
| GET | `/api/v1/auth/github/poll?state=...` | Client polling. Returns `{"status":"pending","auth":null}` or `{"status":"ready","auth":AuthResponse}`. State is consumed once. 410 means expired, 401 means failed. |

First login creates a user from the GitHub login and profile. Accounts match on numeric `github_id`. Nickname and avatar can be changed later in the client.

### Telegram login

Same flow as GitHub, backed by a Telegram bot (`TELEGRAM_BOT_TOKEN`).

| Method | Path | Description |
|---|---|---|
| GET | `/api/v1/auth/telegram/start` | Returns `link` (a `https://t.me/<bot>?start=<payload>` URL), `state`, `expiresAt`. 503 when `TELEGRAM_BOT_TOKEN` is not set. |
| GET | `/api/v1/auth/telegram/poll?state=...` | Client polling. `{"status":"pending","auth":null}` until the user presses Start in the bot, then `{"status":"ready","auth":AuthResponse}`. State is consumed once. |

Accounts match on numeric Telegram user id.

Rate limits are per IP in a 60 second window. Auth and admin paths allow 30 requests per minute (`AUTH_RATE_LIMIT`). Username checks allow 120 (`AVAILABILITY_RATE_LIMIT`). Exceeding a limit returns 429.

## 2. Users

UserDto fields: `id`, `username`, `nickname`, `bio`, `avatarUrl`, `createdAt`, `updatedAt`, `online`, `lastSeenAt`, `status` (`online`, `idle`, `dnd`, `invisible`), `statusUntil`, `avatarDisplayUrl`, `bannerUrl`, `birthDate` (null when hidden from the viewer), `showBirthDate`, `isBot`. `isBot` is true for the built-in `wisp_official` and `wisp_test` users and for every user-created bot account.

| Method | Path | Body or parameters | Response |
|---|---|---|---|
| GET | `/api/v1/users/me` | none | `{"user": UserDto}` |
| PATCH | `/api/v1/users/me` | `{"nickname"?, "username"?, "bio"?, "birthDate"?, "showBirthDate"?}` | `{"user": UserDto}` |
| PATCH | `/api/v1/profile` | `{"birthDate"?, "showBirthDate"?}` | `{"user": UserDto}`, birth date settings only |
| GET | `/api/v1/users/search?q=...` | username, nickname or bio substring, case insensitive | `{"users": [UserDto]}`, up to 20, without self |
| GET | `/api/v1/users/username-available?username=...` | public | `{"username", "available", "reason": "invalid" \| "reserved" \| "taken" \| null}` |
| POST | `/api/v1/users/me/avatar` | multipart field `avatar` | `{"user": UserDto}` |
| DELETE | `/api/v1/users/me/avatar` | none | `{"user": UserDto}` |
| POST | `/api/v1/users/me/banner` | multipart field `banner` | `{"user": UserDto}` |
| DELETE | `/api/v1/users/me/banner` | none | `{"user": UserDto}` |
| GET | `/api/v1/users/{id}` | UUID | `{"user": UserDto}` |
| GET | `/api/v1/users/username/{username}` | username | `{"user": UserDto}` |

Nickname is at most 50 characters and not unique. Username matches `^[a-z][a-z0-9_]{2,31}$`, is unique and has reserved names such as `admin`, `root` and `wisp`. Bio is at most 300 characters. Avatars are JPEG, PNG or GIF, up to 4096 by 4096 and 5 MiB. Banners are stored under `/media/banners/` and limited by `MAX_BANNER_BYTES`, 25 MiB. There is no friend list, direct chats are created from a username.

## 3. Chats and messages

ChatDto fields: `id`, `kind` (`direct`, `favorites` or `secret`), `title`, `username`, `avatarUrl`, `createdAt`, `peerUserId`, `lastMessageText`, `lastMessageAt`, `peerOnline`, `peerLastSeenAt`, `peerStatus`, `peerTyping`, `unreadCount` (integer), `avatarDisplayUrl`, `pinned` (boolean, per viewer), `muted` (boolean, per viewer), `mutedUntil` (instant or null), `peerBio`, `isBot`, `systemBot`. `isBot` is true when the peer is a bot (`wisp_official`, `wisp_test` or a user-created bot). `systemBot` is true **only** for the official `wisp_official` bot — `wisp_test` and user bots always have `systemBot: false`. See [BOTS.md](BOTS.md) for the bot API.

MessageDto fields: `id`, `chatId`, `sender` with `id`, `username`, `nickname`, `avatarUrl`, `text`, `algorithm` (`plain` for server-decrypted cloud messages and legacy records, `ignis-v1` for secret-chat envelopes; the database-only `GOST34.12-2015/KUZNYECHIK/CTR` at-rest tag is not exposed as the content algorithm), `kind` (`text`, `voice`, `call`, `photo`, `video`, `file`, `poll`, `bot`, `bot_callback` or `ignis`), `createdAt`, `replyTo` or null, `status` (`sent` or `read`), `pinScope` (`me`, `chat` or null), `editedAt`, `forwardedFromSenderNickname`, `forwardedFromText`, `buttons` (for bot messages) and `callbackData` (for bot callbacks). See [BOTS.md](BOTS.md) for the bot API.

The `status` field is relative to the viewer. `read` appears on your own messages after the peer reads them. `nextCursor` is currently always null.

`unreadCount` counts messages from other participants newer than the viewer's stored read timestamp. Own messages and messages hidden by the viewer are excluded. `POST /api/v1/chats/{chatId}/read` updates that timestamp, so the next `GET /api/v1/chats` reports `unreadCount: 0` for the chat. The client also keeps a live session count from `message.created` events and shows the larger of the server count and the local count.

| Method | Path | Body or parameters | Response |
|---|---|---|---|
| GET | `/api/v1/chats?limit=30` | limit 1 to 100 | `{"items": [ChatDto], "nextCursor": null}` |
| POST | `/api/v1/chats` | `{"username": "peer", "secret": false}` | 201 ChatDto, idempotent, sends `chat.updated`. `secret: true` creates an E2EE chat (section 9) |
| POST | `/api/v1/chats/{chatId}/typing` | none | 204, TTL 5 seconds, WS `typing` |
| POST | `/api/v1/chats/{chatId}/read` | none | 204, WS `messages.read` |
| POST | `/api/v1/chats/{chatId}/pin` | none | 204, pins the chat for you |
| DELETE | `/api/v1/chats/{chatId}/pin` | none | 204, unpins |
| POST | `/api/v1/chats/{chatId}/mute` | `{"minutes"?: int}`, optional body | 204, mutes for you; `minutes` sets `mutedUntil` |
| DELETE | `/api/v1/chats/{chatId}/mute` | none | 204, unmutes |
| DELETE | `/api/v1/chats/{chatId}` | none | 204, deletes or hides the chat, WS `chat.deleted` |
| GET | `/api/v1/chats/{chatId}/messages?limit=50` | limit 1 to 100 | `{"items": [MessageDto], ...}`, newest window |
| GET | `/api/v1/chats/{chatId}/pins` | none | `{"items": [MessageDto], ...}`, all visible pins |
| POST | `/api/v1/chats/{chatId}/messages` | `{"text", "replyToId"?, "algorithm"?, "kind"?, "forwardedFrom"?, "forwardedPreview"?}` | 201 MessageDto |
| POST | `/api/v1/chats/{chatId}/messages/voice` | multipart, section 5 | 201 MessageDto |
| POST | `/api/v1/chats/{chatId}/messages/media` | multipart `file`, `kind` (`photo`, `video` or `file`) | 201 MessageDto, encrypted payload with `url`, `fileName`, `sizeBytes`, `mime`, WS `message.created` |
| POST | `/api/v1/chats/{chatId}/polls` | `{"question", "options": [string]}` | 201 PollDto, WS `message.created` and `poll.updated` |
| GET | `/api/v1/chats/{chatId}/polls/{pollId}` | none | 200 PollDto |
| POST | `/api/v1/chats/{chatId}/polls/{pollId}/vote` | `{"optionId"}` | 200 PollDto, WS `poll.updated` |
| PATCH | `/api/v1/chats/{chatId}/messages/{messageId}` | `{"text"}` or a new Ignis envelope | 200 MessageDto, own text messages only, sets `editedAt` |
| POST | `/api/v1/chats/{chatId}/messages/forward` | `{"fromChatId", "messageId"}` | 201 MessageDto in the target chat |
| DELETE | `/api/v1/chats/{chatId}/messages/{messageId}` | `{"forEveryone": bool}`, default false | 204 |
| POST | `/api/v1/chats/{chatId}/messages/{messageId}/pin` | `{"scope": "me" \| "chat"}` | 204 |
| DELETE | `/api/v1/chats/{chatId}/messages/{messageId}/pin` | `{"scope": "me" \| "chat"}` | 204 |

PollDto fields: `id`, `question`, `options` with `id`, `text`, `votes`, `totalVotes`, `closed`, `votedOptionIdSet`, `myVoteOptionId`. A question is 1 to 500 code points and a poll has 2 to 10 options of 1 to 200 code points. One vote per user, a later vote replaces the earlier one. A poll is stored as an encrypted message with `kind:"poll"`.

Text length is 1 to the current `maxTextLength` limit, 4000 by default. The limit is configurable and changes through the admin API. Replies must be in the same chat. `GET /chats` also sends a presence heartbeat and creates a `Favorites` self chat for notes and forwarding to yourself. With `forEveryone=true`, delete removes the message for everyone. Deleting other people's messages requires `ALLOW_DELETE_OTHERS_MESSAGES=true`, otherwise the server returns 403 `DELETE_OTHERS_DISABLED`. With `false`, the message is hidden only for you. Forwarding decrypts the original and encrypts it again for the target chat; forwarding Ignis envelopes through the server is rejected with 400 `IGNIS_FORWARD` — the client re-sends a freshly encrypted copy itself (section 9). Damaged messages return 400 `MESSAGE_DAMAGED`. Forwarded messages include `forwardedFromSenderNickname` and `forwardedFromText` with up to 300 characters. `forwardedFromText` is a human sentence and never raw JSON for voice, call, poll and media messages: `Voice message`, `Missed call` or `Voice call`, `Poll: <question>` or `Poll`, `Photo`, `Video`, `File`. Pin scope `me` is visible only to you, `chat` to everyone in the chat. Calls are not a separate REST resource. The server writes `kind:"call"` messages with `text` set to `{"status":"ended"|"missed"|"declined"|"cancelled","durationSec":N}` and delivers them as normal `message.created` events.

## 4. Presence, config and RTC

| Method | Path | Body or parameters | Response |
|---|---|---|---|
| POST | `/api/v1/presence/heartbeat` | none | 204. Online means an active WebSocket or a heartbeat newer than 25 seconds. |
| POST | `/api/v1/presence/status` | `{"status": "online" \| "idle" \| "dnd" \| "invisible", "durationMinutes"?: int}` | 200, sets the manual status; unknown values fall back to `online`, status expires after `durationMinutes` |
| GET | `/api/v1/client-config` | none | `{"allowDeleteOthersMessages": bool, "limits": Limits}` |
| GET | `/api/v1/rtc/config` | none | `{"iceServers": [...]}`. The TURN entry appears only when `TURN_URLS` is set. |
| GET | `/healthz` | none | Public, no prefix. `{"status":"ok"}` |
| GET | `/readyz` | none | Public. `{"status":"ready"}` or 503 `DB_UNAVAILABLE` |

Limits fields are `maxTextLength`, `maxVoiceSeconds`, `maxCallMinutes` and `maxFileBytes`. Defaults are 4000, 300, 0 (unlimited calls) and 524288000 bytes.

```json
{ "allowDeleteOthersMessages": true, "limits": { "maxTextLength": 4000, "maxVoiceSeconds": 300, "maxCallMinutes": 0, "maxFileBytes": 524288000 } }
```

Public media paths are served from `UPLOAD_DIR` with `Cache-Control: public, max-age=86400`:

- `/media/avatars/<uuid>.<jpg|png|gif>`
- `/media/avatars/default/<key>.png` — generated initial PNG for users without an uploaded/GitHub avatar
- `/media/voice/<uuid>.<ext>`
- `/media/media/<yyyy>/<mm>/<uuid>.<ext>` for chat media
- `/media/banners/<uuid>.<ext>` for profile banners

`avatarUrl` in responses is absolute, using `PUBLIC_BASE_URL`. GitHub users may have a GitHub avatar URL and stays `null` when no avatar is set. `avatarDisplayUrl` is the URL clients should render: it falls back to the generated initial PNG when `avatarUrl` is `null`, so every client shows the same glyph.

## 5. Voice messages

POST `/api/v1/chats/{chatId}/messages/voice` uses `multipart/form-data` with these fields:

- `audio`: the file
- `durationSec`: optional integer, capped at `maxVoiceSeconds` (300 by default)
- `replyToId`: optional UUID

The file must be non-empty and at most the current `maxFileBytes` limit, 524288000 bytes by default. Allowed formats are webm, ogg, mp3, wav, m4a and mp4. mp4 and m4a are stored as `.m4a`. Other formats return 415. Files are saved to `UPLOAD_DIR/voice/<uuid>.<ext>`. The stored message has `kind:"voice"` and encrypted `text` equal to `{"path":"/media/voice/<uuid>.<ext>","durationSec":N}`. API and WebSocket responses replace `path` with an absolute URL built from `PUBLIC_BASE_URL`.

## 6. Voice transcripts

| Method | Path | Body or parameters | Response |
|---|---|---|---|
| GET | `/api/v1/messages/{messageId}/transcript` | none, member of the chat | `{"text": "...", "source": "..."}`, `{"text": "", "source": "none"}` when absent |
| POST | `/api/v1/messages/{messageId}/transcript/recognize` | multipart field `audio` | `{"text", "confidence", "source"}`; returns the stored transcript when one exists, `{"engine": false}` when no speech engine is configured on the server |

A finished recognition is broadcast to the chat as a WS `message.transcript` frame. Both endpoints check chat membership and return 404 otherwise.

## 7. Link previews

| Method | Path | Parameters | Response |
|---|---|---|---|
| GET | `/api/v1/link-preview?url=...` | http/https URL, up to 2048 characters | 200 LinkPreviewDto, 404 when nothing could be fetched, 400 for a bad URL |

LinkPreviewDto fields: `url`, `host`, `title`, `thumbnail`. Results are cached on the server for several minutes. Fetching can go through an HTTP proxy (`LINK_PREVIEW_PROXY`, section 11).

## 8. WebSocket `/api/v1/ws`

Connect to `ws://host:8080/api/v1/ws?token=<accessToken>`. The JWT is checked during the handshake, there is no login frame. On connect the server sends a `limits` frame and a presence heartbeat, broadcasts `presence` to peers and delivers pending call invites. When the last socket closes, the user goes offline and `presence` is broadcast. Multiple sessions per user are supported.

### Noise channel (client ↔ server)

After the handshake the client can upgrade the socket to an encrypted Noise channel:

1. Client sends `{"type":"noise.init","m1":"<base64>"}` (X25519 + XWing/ML-KEM-768 against `GET /api/v1/noise/server`).
2. Server answers `{"type":"noise.accept","m2":"<base64>"}`.
3. Client sends `{"type":"noise.fin","m3":"<base64>"}`.
4. Server answers `{"type":"noise.ready","sid":"<ws session id>"}` and registers the session REST key for Ignis Cloud (section 9).

After that every frame — client to server and server to client — is wrapped as `{"type":"ne", ...}`: an encrypted Noise payload whose plaintext is the normal frame below. The server unwraps `ne` and dispatches the inner frame; encrypted REST goes through the `X-Ignis-Cloud` header instead (section 9). Plain frames keep working for older clients.

Client to server frames:

| `type` | Fields | Effect |
|---|---|---|
| `ping` | none | Returns `pong` |
| `typing` | `chatId` | Relayed to chat members as `typing`, except the sender |
| `read` | `chatId` | Marks as read, broadcasts `messages.read` |
| `call.invite` | `chatId`, `callId` (UUID from client) | Creates the call in memory, sends `call.invite` to the peer |
| `call.accept` | `callId` | Peer receives `call.accepted` |
| `call.reject` | `callId` | Peer receives `call.rejected`, chat gets declined |
| `call.end` | `callId`, `reason?` default `hangup` | Peer receives `call.ended`, chat gets ended or missed |
| `call.signal` | `callId`, `kind` (`offer`, `answer`, `ice`), `data` | Relayed to the peer as is |
| `call.rejoin` | `callId` | Peer receives `call.peer-rejoined` so ICE restart can run |

`typing` frames are sent by the client and relayed by the server. The REST `POST /chats/{chatId}/typing` path produces the same event. Unknown types are ignored.

Server to client frames:

| `type` | Fields | Recipients |
|---|---|---|
| `pong` | none | Requester |
| `limits` | `limits` with `maxTextLength`, `maxVoiceSeconds`, `maxCallMinutes`, `maxFileBytes` | Each client on connect, all clients after an admin limits change |
| `message.created` | `chatId`, `message` | Chat members, plus `chat.updated` |
| `message.edited` | `chatId`, `message` | Chat members, plus `chat.updated` |
| `message.deleted` | `chatId`, `messageId`, `forEveryone` | Whole chat if forEveryone, otherwise only the deleter |
| `message.pinned` | `chatId`, `messageId`, `scope`, `actorId`, `pinned` | Actor only for scope me, otherwise the chat |
| `message.transcript` | `messageId`, `chatId`, `text`, `source` | Chat members, when a voice transcript finishes |
| `chat.updated` | `chat` | Each chat member, also on chat creation |
| `chat.deleted` | `chatId` | Chat members |
| `typing` | `chatId`, `userId` | Chat members except the sender |
| `poll.updated` | `chatId`, `poll` (PollDto) | Chat members, on poll create and vote |
| `messages.read` | `chatId`, `readerId`, `readAt`, `upToMessageId?` | Chat members |
| `presence` | `userId`, `online`, `lastSeenAt?`, `status?` | All peers of the user |
| `call.invite` | `callId`, `chatId`, `fromUserId`, `toUserId` | Callee, redelivered on reconnect for calls up to 10 minutes old |
| `call.accepted`, `call.rejected` | `callId`, `chatId`, `fromUserId`, `toUserId` | Peer |
| `call.ended` | `callId`, `chatId?`, `fromUserId?`, `toUserId?`, `reason` | Peer, or both at the 10 minute TTL |
| `call.signal` | `callId`, `chatId`, `fromUserId`, `toUserId`, `kind`, `data` | Peer |
| `call.peer-rejoined` | `callId`, `chatId`, `fromUserId`, `toUserId` | Peer |

Call state lives in memory only and expires after 10 minutes. A server restart sends `call.ended` with reason `server-restart`. Call media goes peer to peer through WebRTC and is never seen by the server. Call security: both clients hash the pair of DTLS certificate fingerprints (SHA3-256 over the sorted, decoded pair) into a 30-digit safety number shown in the call UI; equal numbers on both sides mean the call is not intercepted.

Call flow example:

1. A sends `{"type":"call.invite","chatId":"...","callId":"<uuid>"}`.
2. B receives `call.invite` and sends `call.accept`.
3. A receives `call.accepted`, creates an RTCPeerConnection and sends a `call.signal` offer.
4. B answers with kind `answer`, both sides exchange `ice` signals.
5. Either side sends `call.end` with reason `hangup`.

## 9. Ignis encryption

Ignis is the current encryption stack. It has three layers.

### 9.1 At rest (server database)

- The server root is a 32-byte MasterKey: from `WISP_MASTER_KEY` (hex or Base64) or the file `master.key` next to the database, generated on first start.
- Every user has a random UserKEK, wrapped with the MasterKey (`w1:` prefix). Every chat has a random ChatKey, wrapped with the UserKEK of each member (`w1:` prefix).
- Current cloud messages, replies and payloads use `MessageCipher`: GOST R 34.12-2015 Kuznyechik in CTR mode plus HMAC-SHA-256. The database stores Base64 `ciphertext`, `nonce` and `mac` fields with algorithm `GOST34.12-2015/KUZNYECHIK/CTR`. The key comes from `MESSAGE_KEY` (64 hex characters or Base64 of 32 bytes); when it is empty, a domain-separated key is derived from `JWT_SECRET` so messages remain readable after a restart.
- Ignis secret-chat envelopes retain the ChatKey at-rest layer: XChaCha20-Poly1305, random 24-byte nonce, AAD = chat id, stored as `ign1:base64(nonce‖ct‖tag)`. Legacy `plain` and `ignis-v1` records remain readable through this layer.
- Damaged GOST records are returned as a damaged-message placeholder and cannot be forwarded (`400 MESSAGE_DAMAGED`).

### 9.2 Ignis Cloud (client ↔ server transport)

Application-layer encryption of the whole REST channel:

- The key comes from the Noise handshake of the WebSocket session (HKDF, salt `ignis-rest-v1`) and is registered server-side under the session id.
- Requests and responses are `ign2:base64(nonce24‖ct‖tag)` envelopes, XChaCha20-Poly1305, AAD = `"<METHOD> <uri>"`.
- Clients opt in with the `X-Ignis-Session` header (the WS session id) and `X-Ignis-Cloud`. Requests without the header pass through in plain, so older clients and a just-restarted server keep working.
- Covered: JSON bodies and responses, media downloads (the response body is an `ign2` envelope), JSON answers of multipart uploads. Multipart file parts are encrypted by the clients themselves (`ign2:` inside the part, AAD = `part:<uri>`) and unwrapped by the server (`IgnisCloudParts`).
- Never covered: the WS upgrade itself.

### 9.3 End-to-end (secret chats)

- `POST /api/v1/chats` with `secret: true` creates a chat of kind `secret`. Only there is client-side E2EE allowed.
- Each client generates an Ignis identity (X25519 + XWing/ML-KEM-768) and publishes the public bundle:
  - PUT `/api/v1/ignis/identity` with `{"x25519": "<32 bytes base64>", "xwing": "<1216 bytes base64>"}` → IdentityResponse;
  - GET `/api/v1/ignis/identity/{userId}` → IdentityResponse, 404 when the user has none.
- Private keys never leave the client. The server stores public bundles only.
- Messages are encrypted by the sender (ratchet, double envelope) and sent as `{"text": "<envelope>", "algorithm": "ignis-v1", "kind": "text"}`. The server stores the envelope as an opaque string (up to 12000 characters) and never decrypts it. Envelopes outside secret chats are rejected with 400 `IGNIS_NOT_ALLOWED`.
- Editing sends a fresh envelope. Forwarding an `ignis-v1` message through the server is rejected with 400 `IGNIS_FORWARD`; the client decrypts and re-sends a new envelope itself.
- The web and desktop clients negotiate the session over the call signaling channel and keep the ratchet state locally (`ratchet.ts` on the web client).

## 10. Admin tokens

Send header `X-Admin-Secret` with the value of `ADMIN_SECRET`. This is not a Bearer token. An empty `ADMIN_SECRET` returns 503 `ADMIN_DISABLED`.

| Method | Path | Body | Response |
|---|---|---|---|
| POST | `/api/v1/admin/tokens` | `{"label"?}` up to 80 characters | 201 `{"token": AdminTokenDto, "value": "WISP-..."}`, raw value shown once |
| GET | `/api/v1/admin/tokens` | none | `{"items": [AdminTokenDto]}` |
| DELETE | `/api/v1/admin/tokens/{id}` | none | 204, revokes the token |
| GET | `/api/v1/admin/logs?lines=200` | none | `{"lines": [string]}`, recent in-memory log lines, capped at 1000 |
| POST | `/api/v1/admin/limits` | optional `{"maxTextLength"?, "maxVoiceSeconds"?, "maxCallMinutes"?, "maxFileBytes"?}` | 200 Limits, null fields keep their current values, sends a `limits` frame to all clients |

```json
{ "lines": ["2026-05-23T12:00:00Z INFO  c.g.WispApplication - Started WispApplication"] }
```

AdminTokenDto fields: `id`, `prefix` (`WISP-` plus the first 4 characters), `label`, `userId` (null before activation), `createdAt`, `activatedAt`, `lastUsedAt`, `revokedAt`.

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:8080/api/v1/admin/tokens `
  -Headers @{ "X-Admin-Secret" = "<your ADMIN_SECRET>" } `
  -ContentType "application/json" -Body '{"label":"friend"}'
```

## 11. Server configuration

All variables are environment variables or keys in a `.env` file in the working directory.

| Variable | Default | Purpose |
|---|---|---|
| `HTTP_PORT` | `8080` | HTTP port |
| `DATABASE_PATH` | `./data/wisp.db` | SQLite file, migrations V1 to V19 |
| `JWT_SECRET` | none | Required, at least 32 characters |
| `JWT_ISSUER` | `wisp` | JWT issuer |
| `ACCESS_TOKEN_TTL` | `PT15M` | Access token lifetime |
| `REFRESH_TOKEN_TTL` | `P30D` | Must be longer than access lifetime |
| `WISP_MASTER_KEY` | generated `master.key` | 32-byte hex/Base64 server root key for the at-rest key hierarchy (section 9.1) |
| `UPLOAD_DIR` | `./data/uploads` | Root for `avatars/`, `banners/`, `voice/` and `media/` |
| `PUBLIC_BASE_URL` | `http://localhost:8080` | Prefix for absolute media URLs |
| `MAX_AVATAR_BYTES` | `5242880` | Avatar limit, 5 MiB |
| `MAX_BANNER_BYTES` | `26214400` | Banner limit, 25 MiB |
| `MAX_FILE_BYTES` | `524288000` | Multipart limit and max size for voice and media uploads |
| `MAX_REQUEST_BYTES` | `528482304` | Total multipart request limit (500 MB plus form overhead) |
| `MAX_SWALLOW_BYTES` | `528482304` | Multipart swallow size, so oversized requests return 413 |
| `MAX_TEXT_LENGTH` | `4000` | Max message length in code points |
| `MAX_VOICE_SECONDS` | `300` | Max voice message duration |
| `MAX_CALL_MINUTES` | `0` | Max call length, 0 means unlimited |
| `LOG_LINES` | `400` | In-memory log lines kept for the admin logs API |
| `AUTH_RATE_LIMIT` | `30` | Auth requests per minute per IP |
| `AVAILABILITY_RATE_LIMIT` | `120` | Username checks per minute per IP |
| `CORS_ORIGINS` | `*` | Allowed origins |
| `AUTO_MIGRATE` | `true` | Apply migrations on startup |
| `ALLOW_DELETE_OTHERS_MESSAGES` | `true` | Allow deleting other people's messages, exposed in `/client-config` |
| `ADMIN_SECRET` | empty | Empty disables the admin API |
| `MESSAGE_KEY` | empty (derived from `JWT_SECRET`) | 32-byte key for current GOST cloud-message encryption; hex or Base64 |
| `TELEGRAM_BOT_TOKEN` | empty | Enables Telegram login (section 1) |
| `TELEGRAM_PROXY` | empty | Optional proxy for Telegram Bot API calls |
| `LINK_PREVIEW_PROXY` | `http://127.0.0.1:10809` | Optional HTTP proxy for fetching link previews |
| `GITHUB_CLIENT_ID` | empty | GitHub OAuth client ID |
| `GITHUB_CLIENT_SECRET` | empty | GitHub OAuth client secret |
| `GITHUB_CALLBACK_URL` | `http://localhost:8080/api/v1/auth/github/callback` | Must match the OAuth App |
| `GITHUB_SCOPE` | `read:user` | Requested scope |
| `TURN_URLS` | comma separated `turn:...` | TURN servers for `/rtc/config` |
| `TURN_USERNAME` | `wisp` | coturn username |
| `TURN_CREDENTIAL` | `wispturn` | coturn credential |

The four limit values are runtime settings. `POST /api/v1/admin/limits` changes them without a restart and broadcasts a `limits` frame.

Desktop client environment variables: `WISP_API_URL` selects the server (default `http://26.68.224.240:8080`), `WISP_ALLOW_MULTI=1` allows a second app instance, the call UI loads its WebRTC bridge from `Assets/call`.

### Fork checklist

1. Set your own `JWT_SECRET`, `ADMIN_SECRET` and `WISP_MASTER_KEY` (or let the server generate `master.key` and back it up).
2. Set `PUBLIC_BASE_URL` to an address your friends can reach, or avatar and voice links will break.
3. Set up coturn and `TURN_URLS`, `TURN_USERNAME`, `TURN_CREDENTIAL` if calls leave the local network.
4. Create a GitHub OAuth App and set `GITHUB_CALLBACK_URL` if you want GitHub login, or a bot token for Telegram login.
5. In the client, change the branding, the update repository in `UpdateService.DefaultGitHubRepo` and in `make-release.ps1`, and the default `WISP_API_URL`. The in-app console uses `AppLog` and `HostControlService` to start the server, coturn in WSL and Radmin VPN.

## 12. Release assets

| Asset | Use |
|---|---|
| `Wisp-win-x64.zip` | In-app update payload. The updater prefers this asset and extracts `Wisp.exe`. |
| `Wisp-win-x64.zip.sha256` | Checksum for the zip, verified before apply when present. |
| `Wisp-Setup-v1.2.0-win-x64.exe` | Manual install. Also used by the in-app updater when a release has no zip. |
| `Wisp-Setup-v1.2.0-win-x64.exe.sha256` | Checksum for the installer. |

The update source is hardcoded to `https://github.com/RealBibus/Wisp`. An installer update runs with `/VERYSILENT /NORESTART /NOCANCEL /CLOSEAPPLICATIONS`, then the client restarts. After a successful update the success notice and release notes are shown again.

## 13. Wallgen community wallpapers

Wallgen publications belong to the authenticated Wisp account and are shared through the server feed; they are not stored only in a browser or desktop `localStorage`. All four endpoints require `Authorization: Bearer` (they are not public paths).

| Method | Path | Body | Response |
|---|---|---|---|
| GET | `/api/v1/wallpapers` | none | `{"items": [WallpaperDto]}`, newest first, at most 100 |
| POST | `/api/v1/wallpapers` | `{"title", "settingsJson", "thumbnailData"}` | 201 WallpaperDto |
| POST | `/api/v1/wallpapers/{id}/download` | none | `{"fileName", "thumbnailData"}`, increments the download counter |
| DELETE | `/api/v1/wallpapers/{id}` | none | 204, owner only |

`WallpaperDto` fields: `id`, `title`, `author` (nickname), `authorUsername`, `thumbnailData`, `settingsJson`, `createdAt`, `downloads` (integer counter).

Limits: `title` is required, up to 100 code points. `settingsJson` is optional (defaults to `{}`), up to 8000 characters and must be a JSON object. `thumbnailData` is required: a PNG or JPEG data URL (`data:image/png;base64,...` or `data:image/jpeg;base64,...`), up to 8 000 000 characters, with the decoded image at most 6 000 000 bytes. `download` returns a safe file name built from the title plus the `.png`/`.jpg` extension and the same `thumbnailData`.

The desktop Wallgen WebView sends download and set-background messages to the native messenger, which saves the image in `Downloads/Wisp Desktop` and can use it as the chat background. The desktop Wallgen opens full-window with a side close button; Settings → Appearance also has **Выбрать обои Wallgen**.

## 14. Bots

Bots are regular user accounts with `isBot: true`. Only the official `wisp_official` bot has `systemBot: true` in `ChatDto`; `wisp_test` and user-created bots do not. Full behavior (built-in bots, greetings, capabilities, buttons) is described in [BOTS.md](BOTS.md).

| Method | Path | Auth | Body | Response |
|---|---|---|---|---|
| POST | `/api/v1/bots` | Bearer | `{"name"?, "description"?, "greeting"?, "capabilities"?}` | 201 `{"bot": BotDto, "apiKey": "..."}` — `apiKey` shown once |
| GET | `/api/v1/bots` | Bearer | none | `{"items": [BotDto]}`, own bots |
| PATCH | `/api/v1/bots/{botId}` | Bearer, owner | same fields as create | 200 BotDto |
| DELETE | `/api/v1/bots/{botId}` | Bearer, owner | none | 204, deletes the bot and its user account |
| POST | `/api/v1/bots/callback/{botUserId}` | Bearer (the pressing user) | `{"messageId", "callbackData"}` | 201 MessageDto with `kind: "bot_callback"` |
| POST | `/api/v1/bot-api/{botId}/send` | `X-Bot-Api-Key` | `{"userId", "text", "buttons"?}` | 201 MessageDto |
| GET | `/api/v1/bot-api/{botId}/messages?limit=50` | `X-Bot-Api-Key` | limit clamped to 1–100 | `{"items": [MessageDto], "nextCursor": null}` |

`BotDto` fields: `id`, `name`, `description`, `createdAt`, `botUserId`, `username` (`bot_<random>`), `greeting`, `capabilities` (subset of `time`, `weather`, `echo`, default `echo`).

`/api/v1/bot-api/**` is excluded from the Bearer filter and authenticates with the `X-Bot-Api-Key` header instead; a wrong key returns 401 `BOT_API_UNAUTHORIZED`. The API key is stored only as a SHA-256 hash. Messages sent with `buttons` are stored as `kind: "bot"` with a JSON payload; the callback endpoint stores `kind: "bot_callback"` with `{messageId, callbackData, label}`. In both cases `MessageDto.text` is the decoded human-readable text, `buttons` carries the button list and `callbackData` the pressed value — raw JSON is never shown to clients.

## 15. Admin service controls

Global service switches are stored in `service_toggles` and are managed with the existing `X-Admin-Secret` header. They are not user settings and cannot be changed through the ordinary Bearer API.

| Method | Path | Body | Description |
|---|---|---|---|
| GET | `/api/v1/admin/services` | none | List all service switches |
| PUT | `/api/v1/admin/services/{service}` | `{"enabled": false}` | Enable or disable a service |
| GET | `/api/v1/admin/users/{userId}/admin` | none | Read a user's admin role |
| PUT | `/api/v1/admin/users/{userId}/admin` | `{"admin": true}` | Grant or revoke the admin role |

Known services are `login_telegram`, `login_github`, `login_server_token`, `send_messages`, `send_media`, `edit_profile`, `create_bots` and `wallgen`. Disabled operations return `403 SERVICE_DISABLED`. Refresh and logout remain available so existing sessions can be closed or renewed. `wallgen` disables the Wallgen feed and its publish/download/delete operations; `create_bots` disables bot creation while bot management remains available.

`GET /api/v1/client-config` now includes `serviceToggles`, a map of service name to boolean, so clients can hide or disable controls. The admin role is stored as `users.is_admin`; the `dev` account is provisioned with that role by migration V27.
