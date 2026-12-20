# Wisp Bots

Python SDK and official bot for the Wisp messenger.

## Contents

- **`wisp_bots/`** — Python package (SDK) for building your own Telegram bots
- **Official Wisp Bot** — sends Telegram notifications about security events (logins)
- **`examples/`** — example of your own bot
- **`tests/`** — unit tests

## Installation

```bash
cd wisp/bots
pip install -e .
# or with dev dependencies:
pip install -e ".[dev]"
```

## Quick Start: Your Own Bot

```python
from wisp_bots import TelegramClient, on_message, on_command

client = TelegramClient()  # Reads TELEGRAM_BOT_TOKEN from env

@on_command("start")
def handle_start(update, client):
    chat_id = update["message"]["chat"]["id"]
    client.send_message(chat_id=chat_id, text="Hello!")

@on_message
def handle_message(update, client):
    print(f"Received: {update}")
```

See `examples/my_bot.py` for a complete working example.

## Official Wisp Bot

The official bot receives security events from the Wisp Spring Boot server
and sends Telegram notifications about new logins.

**Default port: 8081** (Spring server uses 8080).

See [README-official-bot.md](README-official-bot.md) for setup instructions.

## API Reference

### TelegramClient

```python
client = TelegramClient(token="YOUR_TOKEN")  # or set TELEGRAM_BOT_TOKEN env

client.send_message(chat_id=123, text="Hello")
client.send_photo(chat_id=123, photo="https://example.com/photo.jpg")
client.send_document(chat_id=123, document="file_id")
client.get_me()
client.get_chat(chat_id=123)
client.set_webhook(url="https://example.com/webhook", secret_token="secret")
```

### Decorators

```python
@on_command("mycommand")   # Handle /mycommand
@on_message                 # Handle all non-command messages
```

### Webhook

```python
handler = WebhookHandler(secret="my_secret")
handler.on_update(lambda update: print(update))
# Use as WSGI app: handler(environ, start_response)
```

## Development

```bash
# Run tests
pytest tests/

# Run with coverage
pytest --cov=wisp_bots tests/
```

## Environment Variables

| Variable | Description |
|----------|-------------|
| `TELEGRAM_BOT_TOKEN` | Telegram bot token from @BotFather |
| `WISP_WEBHOOK_SECRET` | Secret for verifying webhook requests (server must send it in `X-Telegram-Bot-Api-Secret-Token` header) |
| `HOST` | Server bind host (default: 0.0.0.0) |
| `PORT` | Server bind port (default: **8081**) |
| `LOG_LEVEL` | Logging level (default: INFO) |
