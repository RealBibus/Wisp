"""Webhook handling with secret token verification.

Provides a WSGI-compatible webhook handler that verifies the secret token
sent by Telegram in the X-Telegram-Bot-Api-Secret-Token header.
"""

import hmac
import json
import logging
import os
from typing import Callable, Optional, Dict, Any, List

logger = logging.getLogger(__name__)


def verify_secret(received: Optional[str], expected: str) -> bool:
    """Constant-time comparison of secret tokens.

    Args:
        received: Token from X-Telegram-Bot-Api-Secret-Token header
        expected: Expected secret token

    Returns:
        True if tokens match (or expected is empty), False otherwise
    """
    if not expected:
        return True  # No secret configured — accept all
    if not received:
        return False
    return hmac.compare_digest(received, expected)


class WebhookHandler:
    """WSGI application for handling Telegram bot webhooks.

    Usage:
        handler = WebhookHandler(secret="my_secret")
        handler.on_update(lambda update: print(update))

        # In your web framework:
        # app.route('/webhook/telegram', methods=['POST'])(handler)
    """

    def __init__(self, secret: Optional[str] = None):
        self.secret = secret or os.environ.get("WISP_WEBHOOK_SECRET", "")
        self._update_handlers: List[Callable[[Dict[str, Any]], None]] = []

    def on_update(self, handler: Callable[[Dict[str, Any]], None]):
        """Register a handler for incoming updates.

        Args:
            handler: Function that receives the update dict
        """
        self._update_handlers.append(handler)
        return handler

    def process_update(self, update: Dict[str, Any]) -> None:
        """Process a single update through all registered handlers."""
        for handler in self._update_handlers:
            try:
                handler(update)
            except Exception as e:
                logger.error(f"Error in update handler: {e}", exc_info=True)

    def __call__(self, environ: Dict, start_response: Callable) -> List[bytes]:
        """WSGI entry point."""
        if environ.get("REQUEST_METHOD") != "POST":
            start_response("405 Method Not Allowed", [("Content-Type", "text/plain")])
            return [b"Method Not Allowed"]

        # Verify secret token
        received_secret = environ.get("HTTP_X_TELEGRAM_BOT_API_SECRET_TOKEN")
        if not verify_secret(received_secret, self.secret):
            logger.warning("Invalid webhook secret token")
            start_response("403 Forbidden", [("Content-Type", "text/plain")])
            return [b"Forbidden"]

        # Read and parse body
        try:
            body_size = int(environ.get("CONTENT_LENGTH", 0))
            body = environ["wsgi.input"].read(body_size)
            update = json.loads(body)
        except (ValueError, json.JSONDecodeError) as e:
            logger.error(f"Invalid JSON in webhook body: {e}")
            start_response("400 Bad Request", [("Content-Type", "text/plain")])
            return [b"Bad Request"]

        # Process update
        self.process_update(update)

        start_response("200 OK", [("Content-Type", "text/plain")])
        return [b"OK"]
