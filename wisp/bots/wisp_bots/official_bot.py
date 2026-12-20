"""Official Wisp bot — sends Telegram notifications about security events.

Receives POST requests from the Wisp Spring Boot server with login/security
events and forwards them to the user's Telegram as readable notifications.

Expected JSON payload from server:
    {
        "userId": 123,
        "username": "john_doe",
        "telegramId": 987654321,  // or null
        "device": "iPhone 14 Pro",
        "platform": "iOS",
        "ip": "192.168.1.100",
        "city": "Moscow",          // or null
        "api": "mobile-api",
        "timestamp": "2024-01-15T10:30:00Z"
    }

The server MUST send the header:
    X-Telegram-Bot-Api-Secret-Token: <value of WISP_WEBHOOK_SECRET>

Environment variables:
    TELEGRAM_BOT_TOKEN          — Telegram bot token from @BotFather
    WISP_WEBHOOK_SECRET         — secret to verify incoming requests
    WISP_OFFICIAL_BOT_WEBHOOK_URL — public URL of this bot's webhook
    HOST, PORT                  — server bind address (default: 0.0.0.0:8081)
    LOG_LEVEL                   — logging level (default: INFO)
"""

import html
import json
import logging
import os
from datetime import datetime
from typing import Optional, Dict, Any

from .client import TelegramClient
from .webhook import WebhookHandler

logging.basicConfig(
    level=os.environ.get("LOG_LEVEL", "INFO").upper(),
    format="%(asctime)s [%(levelname)s] %(name)s: %(message)s",
)
logger = logging.getLogger("wisp.official_bot")


def _escape(value: Any) -> str:
    """HTML-escape a value for use with parse_mode='HTML' in Telegram."""
    if value is None:
        return ""
    return html.escape(str(value), quote=False)


def format_security_event(event: Dict[str, Any]) -> str:
    """Format a security event as a readable Telegram message.

    All user-controlled fields are HTML-escaped to prevent
    breaking the message when parse_mode='HTML' is used.
    """
    username = _escape(event.get("username", "unknown"))
    user_id = _escape(event.get("userId", "?"))
    device = _escape(event.get("device", "Unknown device"))
    platform = _escape(event.get("platform", "Unknown"))
    ip = _escape(event.get("ip", "Unknown IP"))
    city_raw = event.get("city")
    city = _escape(city_raw) if city_raw else None
    api = _escape(event.get("api", "unknown"))
    timestamp = event.get("timestamp", "")

    # Format timestamp for readability
    time_str = timestamp
    if timestamp:
        try:
            dt = datetime.fromisoformat(timestamp.replace("Z", "+00:00"))
            time_str = dt.strftime("%d.%m.%Y %H:%M:%S UTC")
        except ValueError:
            pass

    lines = [
        "🔐 <b>New login to Wisp</b>",
        "",
        f"👤 <b>User:</b> @{username} (ID: {user_id})",
        f"📱 <b>Device:</b> {device}",
        f"💻 <b>Platform:</b> {platform}",
        f"🌐 <b>API:</b> {api}",
        f"📍 <b>IP:</b> {ip}",
    ]
    if city:
        lines.append(f"🏙 <b>City:</b> {city}")
    lines.append(f"🕒 <b>Time:</b> {_escape(time_str)}")

    return "\n".join(lines)


class OfficialBot:
    """Official Wisp bot for security event notifications."""

    def __init__(self):
        self.token = os.environ.get("TELEGRAM_BOT_TOKEN")
        self.webhook_secret = os.environ.get("WISP_WEBHOOK_SECRET", "")

        if not self.token:
            raise ValueError(
                "TELEGRAM_BOT_TOKEN environment variable is required. "
                "Get your bot token from @BotFather on Telegram."
            )

        self.client = TelegramClient(token=self.token)
        self.webhook = WebhookHandler(secret=self.webhook_secret)
        self.webhook.on_update(self._handle_update)

        logger.info("Official Wisp bot initialized")

    def _handle_update(self, update: Dict[str, Any]) -> None:
        """Handle an incoming security event from the Wisp server."""
        # The server sends the event directly as the body, not a Telegram update.
        # We treat the whole body as the security event.
        event = update

        telegram_id = event.get("telegramId")
        if telegram_id is None:
            logger.warning(
                "Security event for user @%s (ID: %s) has no telegramId — skipping notification. "
                "Full event: %s",
                event.get("username", "?"),
                event.get("userId", "?"),
                json.dumps(event, ensure_ascii=False),
            )
            return

        message = format_security_event(event)
        try:
            self.client.send_message(
                chat_id=telegram_id,
                text=message,
                parse_mode="HTML",
            )
            logger.info(
                "Notification sent to @%s (telegramId=%s)",
                event.get("username", "?"),
                telegram_id,
            )
        except Exception as e:
            logger.error(
                "Failed to send notification to telegramId=%s: %s",
                telegram_id,
                e,
            )

    def health_check(self) -> Dict[str, Any]:
        """Return health status of the bot."""
        try:
            me = self.client.get_me()
            bot_ok = True
            bot_username = me.get("username", "?")
        except Exception as e:
            bot_ok = False
            bot_username = None
            logger.error("Telegram API health check failed: %s", e)

        return {
            "status": "ok" if bot_ok else "degraded",
            "bot_username": bot_username,
            "webhook_secret_configured": bool(self.webhook_secret),
            "timestamp": datetime.utcnow().isoformat() + "Z",
        }


def create_wsgi_app(bot: OfficialBot):
    """Create a WSGI application that routes requests."""
    def app(environ, start_response):
        path = environ.get("PATH_INFO", "")
        method = environ.get("REQUEST_METHOD", "")

        if path == "/health" and method == "GET":
            health = bot.health_check()
            body = json.dumps(health).encode()
            start_response("200 OK", [
                ("Content-Type", "application/json"),
                ("Content-Length", str(len(body))),
            ])
            return [body]

        if path in ("/webhook/telegram", "/webhook") and method == "POST":
            return bot.webhook(environ, start_response)

        start_response("404 Not Found", [("Content-Type", "text/plain")])
        return [b"Not Found"]

    return app


def main():
    """Entry point for the official bot server."""
    import argparse
    from wsgiref.simple_server import make_server

    parser = argparse.ArgumentParser(description="Wisp")
    parser.add_argument("--host", default=os.environ.get("HOST", "0.0.0.0"))
    parser.add_argument("--port", type=int, default=int(os.environ.get("PORT", "8081")))
    args = parser.parse_args()

    bot = OfficialBot()
    app = create_wsgi_app(bot)

    server = make_server(args.host, args.port, app)
    logger.info("Starting Wisp on http://%s:%d", args.host, args.port)
    logger.info("Webhook URL: http://%s:%d/webhook/telegram", args.host, args.port)
    logger.info("Health check: http://%s:%d/health", args.host, args.port)

    try:
        server.serve_forever()
    except KeyboardInterrupt:
        logger.info("Shutting down...")
        server.server_close()


if __name__ == "__main__":
    main()
