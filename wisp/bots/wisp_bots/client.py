"""Telegram Bot API client for Wisp bots.

Minimal wrapper around the Telegram Bot API using requests.
"""

import os
import requests
from typing import Optional, Dict, Any, Union


class TelegramClient:
    """Client for interacting with the Telegram Bot API.

    Usage:
        client = TelegramClient(token="YOUR_BOT_TOKEN")
        client.send_message(chat_id=123456789, text="Hello!")
    """

    API_BASE = "https://api.telegram.org/bot{token}/{method}"

    def __init__(self, token: Optional[str] = None):
        self.token = token or os.environ.get("TELEGRAM_BOT_TOKEN")
        if not self.token:
            raise ValueError(
                "Telegram bot token is required. "
                "Pass it as argument or set TELEGRAM_BOT_TOKEN env variable."
            )
        self._session = requests.Session()

    def _call(self, method: str, **params) -> Dict[str, Any]:
        """Internal method to call Telegram Bot API."""
        url = self.API_BASE.format(token=self.token, method=method)
        response = self._session.post(url, json=params, timeout=10)
        response.raise_for_status()
        result = response.json()
        if not result.get("ok"):
            raise RuntimeError(f"Telegram API error: {result}")
        return result.get("result", {})

    def send_message(
        self,
        chat_id: Union[int, str],
        text: str,
        parse_mode: Optional[str] = None,
        **kwargs,
    ) -> Dict[str, Any]:
        """Send a text message to a chat.

        Args:
            chat_id: Unique identifier for the target chat
            text: Text of the message
            parse_mode: Optional. Mode for parsing entities in the text
        """
        params = {"chat_id": chat_id, "text": text}
        if parse_mode:
            params["parse_mode"] = parse_mode
        params.update(kwargs)
        return self._call("sendMessage", **params)

    def send_photo(
        self,
        chat_id: Union[int, str],
        photo: str,
        caption: Optional[str] = None,
        **kwargs,
    ) -> Dict[str, Any]:
        """Send a photo to a chat.

        Args:
            chat_id: Unique identifier for the target chat
            photo: Photo to send (file_id, HTTP URL or file path)
            caption: Optional. Photo caption
        """
        params = {"chat_id": chat_id, "photo": photo}
        if caption:
            params["caption"] = caption
        params.update(kwargs)
        return self._call("sendPhoto", **params)

    def send_document(
        self,
        chat_id: Union[int, str],
        document: str,
        caption: Optional[str] = None,
        **kwargs,
    ) -> Dict[str, Any]:
        """Send a document to a chat."""
        params = {"chat_id": chat_id, "document": document}
        if caption:
            params["caption"] = caption
        params.update(kwargs)
        return self._call("sendDocument", **params)

    def get_me(self) -> Dict[str, Any]:
        """Get basic info about the bot."""
        return self._call("getMe")

    def get_chat(self, chat_id: Union[int, str]) -> Dict[str, Any]:
        """Get up-to-date information about a chat."""
        return self._call("getChat", chat_id=chat_id)

    def answer_callback_query(
        self,
        callback_query_id: str,
        text: Optional[str] = None,
        **kwargs,
    ) -> bool:
        """Answer to a callback query."""
        params = {"callback_query_id": callback_query_id}
        if text:
            params["text"] = text
        params.update(kwargs)
        return self._call("answerCallbackQuery", **params)

    def set_webhook(self, url: str, secret_token: Optional[str] = None) -> bool:
        """Set a webhook for the bot.

        Args:
            url: HTTPS URL to send updates to
            secret_token: Optional. Secret token to verify incoming requests
        """
        params = {"url": url}
        if secret_token:
            params["secret_token"] = secret_token
        return self._call("setWebhook", **params)

    def delete_webhook(self) -> bool:
        """Remove webhook integration."""
        return self._call("deleteWebhook")

    def get_webhook_info(self) -> Dict[str, Any]:
        """Get current webhook status."""
        return self._call("getWebhookInfo")
