"""Decorator-based handlers for messages and commands.

Usage:
    from wisp_bots import TelegramClient, on_message, on_command

    client = TelegramClient()

    @on_command("start")
    def handle_start(update, client):
        client.send_message(update["message"]["chat"]["id"], "Hello!")

    @on_message
    def handle_any(update, client):
        print(f"Received: {update}")
"""

import logging
from typing import Callable, Optional, Dict, Any, List

logger = logging.getLogger(__name__)

# Global registry of handlers
_message_handlers: List[Callable] = []
_command_handlers: Dict[str, Callable] = {}


def on_message(handler: Callable) -> Callable:
    """Decorator to register a handler for all incoming messages.

    The handler receives (update, client) where update is the raw
    Telegram update dict and client is a TelegramClient instance.
    """
    _message_handlers.append(handler)
    return handler


def on_command(command: str):
    """Decorator to register a handler for a specific bot command.

    Args:
        command: Command name without the leading slash (e.g. "start")

    Usage:
        @on_command("start")
        def handle_start(update, client):
            ...
    """
    def decorator(handler: Callable) -> Callable:
        _command_handlers[command.lower()] = handler
        return handler
    return decorator


def message_handler(func: Callable) -> Callable:
    """Alias for @on_message."""
    return on_message(func)


def command_handler(command: str):
    """Alias for @on_command."""
    return on_command(command)


def dispatch_update(update: Dict[str, Any], client) -> None:
    """Dispatch an incoming update to the appropriate handlers.

    This is called internally by the webhook handler.
    """
    message = update.get("message")
    if not message:
        return

    text = message.get("text", "")
    entities = message.get("entities", [])

    # Check for bot commands
    for entity in entities:
        if entity.get("type") == "bot_command":
            offset = entity.get("offset", 0)
            length = entity.get("length", 0)
            command_text = text[offset:offset + length]
            # Remove leading / and optional @BotName
            command = command_text.lstrip("/").split("@")[0].lower()
            handler = _command_handlers.get(command)
            if handler:
                try:
                    handler(update, client)
                except Exception as e:
                    logger.error(f"Error in command handler /{command}: {e}", exc_info=True)
            return  # Command handled, skip message handlers

    # No command — call message handlers
    for handler in _message_handlers:
        try:
            handler(update, client)
        except Exception as e:
            logger.error(f"Error in message handler: {e}", exc_info=True)


def get_registered_commands() -> List[str]:
    """Return list of registered command names."""
    return list(_command_handlers.keys())
