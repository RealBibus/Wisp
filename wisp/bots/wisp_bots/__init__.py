"""Wisp Bots SDK — toolkit for building Telegram bots for the Wisp messenger.

Provides:
- Telegram Bot API client (sendMessage, sendPhoto, etc.)
- Webhook handling with secret token verification
- Decorator-based handlers for messages and commands
"""

from .client import TelegramClient
from .webhook import WebhookHandler, verify_secret
from .handlers import message_handler, command_handler, on_message, on_command

__version__ = "0.1.0"
__all__ = [
    "TelegramClient",
    "WebhookHandler",
    "verify_secret",
    "message_handler",
    "command_handler",
    "on_message",
    "on_command",
]
