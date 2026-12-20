# Official Wisp Bot

Telegram bot that sends notifications about security events (new logins)
from the Wisp Spring Boot server.

**Default port: 8081** (the Spring Boot server uses port 8080).

## How it works

```
Wisp Server (Spring Boot, port 8080)
    │ POST JSON security event
    │ Header: X-Telegram-Bot-Api-Secret-Token: <WISP_OFFICIAL_BOT_WEBHOOK_SECRET>
    │ to WISP_OFFICIAL_BOT_WEBHOOK_URL
    ▼
Official Bot (this service, port 8081)
    │ Verifies secret token (HMAC constant-time compare)
    │ HTML-escapes all user-controlled fields
    │ Formats readable message
    │ Sends via Telegram Bot API (parse_mode=HTML)
    ▼
User's Telegram
```

## Setup

### 1. Create a Telegram bot

1. Open Telegram and message [@BotFather](https://t.me/BotFather)
2. Send `/newbot` and follow the instructions
3. Copy the bot token

### 2. Configure environment variables

```bash
cp .env.example .env
# Edit .env and fill in:
```

```bash
TELEGRAM_BOT_TOKEN=123456789:ABCdefGHIjklMNOpqrsTUVwxyz
WISP_WEBHOOK_SECRET=your-very-secret-random-string
WISP_OFFICIAL_BOT_WEBHOOK_URL=https://your-domain.com/webhook/telegram
HOST=0.0.0.0
PORT=8081
LOG_LEVEL=INFO
```

### 3. Install and run

```bash
cd wisp/bots
pip install -e .

# Option 1: using the entry point (default port 8081)
wisp-official-bot

# Option 2: specifying host/port explicitly
wisp-official-bot --host 0.0.0.0 --port 8081

# Option 3: using module
python -m wisp_bots

# Option 4: using the file directly
python wisp_bots/official_bot.py
```

### 4. Configure the Wisp server (Spring Boot)

The server must send the secret in the `X-Telegram-Bot-Api-Secret-Token` header.
Set the following in your Spring Boot server configuration:

```properties
# URL where the server sends security events
wisp.official-bot.webhook-url=https://your-domain.com/webhook/telegram

# Secret — MUST match WISP_WEBHOOK_SECRET on the bot side
wisp.official-bot.webhook-secret=your-very-secret-random-string
```

Or as environment variables on the server:

```bash
WISP_OFFICIAL_BOT_WEBHOOK_URL=https://your-domain.com/webhook/telegram
WISP_OFFICIAL_BOT_WEBHOOK_SECRET=your-very-secret-random-string
```

The server must include this header in every POST request:

```
X-Telegram-Bot-Api-Secret-Token: your-very-secret-random-string
```

### 5. Set up the webhook in Telegram (optional)

If you want Telegram to send updates to your bot (for /start commands etc.):

```python
from wisp_bots import TelegramClient

client = TelegramClient()
client.set_webhook(
    url="https://your-domain.com/webhook/telegram",
    secret_token="your-very-secret-random-string",
)
```

## Webhook Format

The Wisp server sends POST requests with JSON body:

```json
{
  "userId": 123,
  "username": "john_doe",
  "telegramId": 987654321,
  "device": "iPhone 14 Pro",
  "platform": "iOS",
  "ip": "192.168.1.100",
  "city": "Moscow",
  "api": "mobile-api",
  "timestamp": "2024-01-15T10:30:00Z"
}
```

**Required header:**
```
X-Telegram-Bot-Api-Secret-Token: <value of WISP_WEBHOOK_SECRET>
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `userId` | integer | yes | Wisp user ID |
| `username` | string | yes | Wisp username |
| `telegramId` | integer \| null | no | Telegram chat ID for notifications |
| `device` | string | yes | Device model |
| `platform` | string | yes | OS platform (iOS, Android, Windows...) |
| `ip` | string | yes | IP address of the login |
| `city` | string \| null | no | City (if available) |
| `api` | string | yes | Which API was used (mobile-api, web-api...) |
| `timestamp` | string | yes | ISO 8601 timestamp |

**Note:** If `telegramId` is `null`, the event is logged but no Telegram
notification is sent. The bot continues to work normally.

**Security:** All user-controlled fields (`username`, `device`, `platform`,
`ip`, `city`, `api`) are HTML-escaped before sending with `parse_mode=HTML`,
so special characters (`<`, `>`, `&`) cannot break the message formatting.

## Health Check

```
GET http://your-domain:8081/health
```

Response:
```json
{
  "status": "ok",
  "bot_username": "wisp_official_bot",
  "webhook_secret_configured": true,
  "timestamp": "2024-01-15T10:30:00Z"
}
```

## Example Notification

When a security event is received, the user gets a Telegram message:

```
🔐 New login to Wisp

👤 User: @john_doe (ID: 123)
📱 Device: iPhone 14 Pro
💻 Platform: iOS
🌐 API: mobile-api
📍 IP: 192.168.1.100
🏙 City: Moscow
🕒 Time: 15.01.2024 10:30:00 UTC
```

## Security

- The bot verifies the `X-Telegram-Bot-Api-Secret-Token` header on every
  webhook request using constant-time HMAC comparison (if `WISP_WEBHOOK_SECRET` is set)
- **The server's `WISP_OFFICIAL_BOT_WEBHOOK_SECRET` must exactly match the bot's `WISP_WEBHOOK_SECRET`**
- All sensitive data is read from environment variables, never hardcoded
- All user-controlled fields are HTML-escaped before sending to Telegram
- Use HTTPS in production (required by Telegram for webhooks)

## Troubleshooting

| Problem | Solution |
|---------|----------|
| `TELEGRAM_BOT_TOKEN is required` | Set the env variable or check `.env` file |
| Notifications not received | Check that `telegramId` is not null in the event |
| 403 Forbidden on webhook | Verify `WISP_WEBHOOK_SECRET` (bot) == `WISP_OFFICIAL_BOT_WEBHOOK_SECRET` (server), and that the server sends the `X-Telegram-Bot-Api-Secret-Token` header |
| Connection refused | Check `HOST` and `PORT` settings (default: 0.0.0.0:8081) |
| Port 8080 conflict | The bot uses port **8081** by default; Spring server uses 8080 |
| Telegram message formatting broken | Fields are HTML-escaped automatically; check server is not double-escaping |
