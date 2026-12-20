# Wisp Bot API

Wisp bots are regular users with `isBot: true`. They run through your Wisp server and do not require Telegram.

## Built-in bots

### `wisp_official`

The official security bot. It sends a login notification after authentication with a server token, GitHub OAuth, or Telegram. Token refresh does not trigger a notification, and the bot does not message itself.

```text
Security login
User: <username>
Device: <device>
Platform: <platform>
IP: <ip>
City: <city>
Time: <yyyy-MM-dd HH:mm:ss>
```

Unknown values are shown as `unknown`.

### `wisp_test`

A test bot available from **Services → Bot Creator → Open test bot**.

- `/start` and the first direct-chat opening send a greeting with **Time** and **Weather** buttons.
- **Time** returns the current server time.
- **Weather** uses the free Open-Meteo API. The city comes from the user session, with `Moscow` as the fallback.

## Creating a bot

1. Open **Services → Bot Creator** in the desktop app.
2. Enter a name, optional description, greeting, and capabilities: `time`, `weather`, or `echo`.
3. Click **Create bot**.
4. Copy the `apiKey`. It is shown only once.

The server creates a bot user with username `bot_<12 random characters>`.

## Capabilities

- `time`: returns the current server time.
- `weather`: returns real weather data from Open-Meteo.
- `echo`: replies to the pressed button label.

## REST API

### Create a bot

```http
POST /api/v1/bots
Authorization: Bearer <user-access-token>
Content-Type: application/json

{
  "name": "My bot",
  "description": "Notifications for my server",
  "greeting": "Choose an action",
  "capabilities": "time,weather,echo"
}
```

Response `201`:

```json
{
  "bot": {
    "id": "bot-uuid",
    "name": "My bot",
    "description": "Notifications for my server",
    "createdAt": "2026-12-20T13:00:00Z",
    "botUserId": "user-uuid",
    "username": "bot_xxxxxxxxxxxx",
    "greeting": "Choose an action",
    "capabilities": "time,weather,echo"
  },
  "apiKey": "one-time-api-key"
}
```

Validation:

- `name` is required and limited to 100 code points.
- `description` and `greeting` are limited to 1000 code points.
- `capabilities` accepts only `time`, `weather`, and `echo`, separated by commas, semicolons, or whitespace. The default is `echo`.

### List, update, and delete bots

```http
GET /api/v1/bots
PATCH /api/v1/bots/{botId}
DELETE /api/v1/bots/{botId}
```

These endpoints require the bot owner's bearer token. `PATCH` accepts the same fields as creation. `DELETE` removes the bot and its user account.

### Send a message from a bot

```http
POST /api/v1/bot-api/{botId}/send
X-Bot-Api-Key: <bot-api-key>
Content-Type: application/json

{
  "userId": "user-uuid",
  "text": "Hello from my bot"
}
```

Response `201` contains the sent `MessageDto`. An invalid key returns `401 BOT_API_UNAUTHORIZED`. A bot cannot send a message to itself.

### Add buttons

The `/send` body can include up to 10 buttons. Each button requires `text` and at least one of `callbackData` or `url`.

```json
{
  "userId": "user-uuid",
  "text": "Choose an action",
  "buttons": [
    {
      "text": "Connect neural network",
      "callbackData": "neural:connect",
      "style": "primary"
    },
    {
      "text": "Open instructions",
      "url": "https://example.com/help",
      "style": "secondary"
    }
  ]
}
```

Limits:

- `text`: up to 100 code points.
- `callbackData` and `url`: up to 500 code points.
- `url` must start with `http://` or `https://`.
- `style`: `primary`, `secondary`, or `danger`; the default is `secondary`.

Messages with buttons use `kind: "bot"`. The message feed returns the button text separately from the button payload.

### Handle a button callback

```http
POST /api/v1/bots/callback/{botUserId}
Authorization: Bearer <user-access-token>
Content-Type: application/json

{
  "messageId": "message-uuid",
  "callbackData": "neural:connect"
}
```

`botUserId` is the bot message's `sender.id`. The server verifies the direct chat and message ownership, then stores a `bot_callback` message. Built-in `time` and `weather` callbacks are handled automatically. Custom bots receive the capability handler, including `echo`.

### Poll bot messages

```http
GET /api/v1/bot-api/{botId}/messages?limit=50
X-Bot-Api-Key: <bot-api-key>
```

Response:

```json
{
  "items": [
    {
      "id": "message-uuid",
      "text": "Hello from my bot"
    }
  ],
  "nextCursor": null
}
```

The limit is clamped to 1–100. Pagination is not implemented yet, so `nextCursor` is always `null`.

## Example with curl

```bash
curl -X POST "http://localhost:8080/api/v1/bot-api/bot-uuid/send" \
  -H "X-Bot-Api-Key: your-api-key" \
  -H "Content-Type: application/json" \
  -d '{"userId":"user-uuid","text":"Hello from my bot"}'
```

## Security

- The bot API key is shown once and stored only as a SHA-256 hash.
- Never publish the key in client code or logs.
- The Python SDK in `wisp/bots` targets the Telegram Bot API, not the Wisp Bot API. Use the REST endpoints above for Wisp bots.
