"""Example: How to write your own bot using wisp_bots SDK.

Run with:
    export TELEGRAM_BOT_TOKEN="your_token_here"
    export WISP_WEBHOOK_SECRET="your_secret_here"
    python examples/my_bot.py
"""

import os
import logging
from wisp_bots import TelegramClient, WebhookHandler, on_message, on_command

logging.basicConfig(level=logging.INFO)
logger = logging.getLogger(__name__)

# Initialize the Telegram client (token from env or argument)
client = TelegramClient()  # Reads TELEGRAM_BOT_TOKEN from environment

# Create a webhook handler with secret verification
webhook = WebhookHandler(secret=os.environ.get("WISP_WEBHOOK_SECRET", ""))


@on_command("start")
def handle_start(update, client: TelegramClient):
    """Handle the /start command."""
    chat_id = update["message"]["chat"]["id"]
    user_name = update["message"]["from"].get("first_name", "there")
    client.send_message(
        chat_id=chat_id,
        text=f"Hello, {user_name}! 👋\nThis is your own Wisp bot.",
    )


@on_command("help")
def handle_help(update, client: TelegramClient):
    """Handle the /help command."""
    chat_id = update["message"]["chat"]["id"]
    client.send_message(
        chat_id=chat_id,
        text="Available commands:\n/start — greetings\n/help — this message",
    )


@on_message
def handle_any_message(update, client: TelegramClient):
    """Handle all non-command messages."""
    message = update["message"]
    chat_id = message["chat"]["id"]
    text = message.get("text", "")
    logger.info("Received message from %s: %s", chat_id, text)
    # Echo the message back
    client.send_message(chat_id=chat_id, text=f"You said: {text}")


# Connect the webhook to the dispatch mechanism
def dispatch(update):
    from wisp_bots.handlers import dispatch_update
    dispatch_update(update, client)


webhook.on_update(dispatch)


def main():
    """Run the bot as a simple WSGI server."""
    from wsgiref.simple_server import make_server

    host = os.environ.get("HOST", "0.0.0.0")
    port = int(os.environ.get("PORT", "8081"))

    def app(environ, start_response):
        path = environ.get("PATH_INFO", "")
        if path == "/health":
            body = b'{"status": "ok"}'
            start_response("200 OK", [("Content-Type", "application/json")])
            return [body]
        if path == "/webhook/telegram":
            return webhook(environ, start_response)
        start_response("404 Not Found", [("Content-Type", "text/plain")])
        return [b"Not Found"]

    server = make_server(host, port, app)
    logger.info("Bot listening on http://%s:%d", host, port)
    logger.info("Webhook: http://%s:%d/webhook/telegram", host, port)
    server.serve_forever()


if __name__ == "__main__":
    main()
