"""Tests for the official Wisp bot."""

import os
import pytest
from unittest.mock import patch, MagicMock

from wisp_bots.official_bot import format_security_event, OfficialBot


def test_format_security_event_full():
    event = {
        "userId": 123,
        "username": "john_doe",
        "telegramId": 987654321,
        "device": "iPhone 14 Pro",
        "platform": "iOS",
        "ip": "192.168.1.100",
        "city": "Moscow",
        "api": "mobile-api",
        "timestamp": "2024-01-15T10:30:00Z",
    }
    msg = format_security_event(event)

    assert "john_doe" in msg
    assert "iPhone 14 Pro" in msg
    assert "iOS" in msg
    assert "192.168.1.100" in msg
    assert "Moscow" in msg
    assert "mobile-api" in msg
    assert "15.01.2024" in msg


def test_format_security_event_nullable_city():
    event = {
        "userId": 123,
        "username": "jane",
        "telegramId": 555,
        "device": "Desktop",
        "platform": "Windows",
        "ip": "10.0.0.1",
        "city": None,
        "api": "web-api",
        "timestamp": "2024-06-01T12:00:00Z",
    }
    msg = format_security_event(event)

    assert "jane" in msg
    assert "Desktop" in msg
    assert "City" not in msg  # City should be omitted when null


def test_format_security_event_missing_fields():
    event = {"userId": 1, "username": "test"}
    msg = format_security_event(event)

    assert "test" in msg
    assert "Unknown" in msg  # Should have fallback values


def test_format_security_event_html_escapes_special_chars():
    """Special HTML characters must be escaped to not break parse_mode='HTML'."""
    event = {
        "userId": 123,
        "username": "user<script>alert(1)</script>",
        "telegramId": 555,
        "device": "Phone & Tablet <b>bold</b>",
        "platform": "iOS & Android",
        "ip": "192.168.1.1",
        "city": "Moscow & <b>SPb</b>",
        "api": "mobile<api>",
        "timestamp": "2024-01-15T10:30:00Z",
    }
    msg = format_security_event(event)

    # Raw HTML tags from user input should NOT appear unescaped
    assert "<script>" not in msg
    assert "<b>bold</b>" not in msg
    assert "<b>SPb</b>" not in msg
    assert "mobile<api>" not in msg

    # Escaped versions should be present
    assert "&lt;script&gt;" in msg
    assert "&amp;" in msg  # & escaped
    assert "&lt;b&gt;" in msg

    # The legit <b> tags from the template should still be present
    assert "<b>User:</b>" in msg
    assert "<b>Device:</b>" in msg


@patch.dict(os.environ, {"TELEGRAM_BOT_TOKEN": "test_token", "WISP_WEBHOOK_SECRET": "sec"})
def test_official_bot_requires_token():
    with patch.dict(os.environ, {}, clear=True):
        with pytest.raises(ValueError):
            OfficialBot()


@patch.dict(os.environ, {"TELEGRAM_BOT_TOKEN": "test_token"})
@patch("wisp_bots.official_bot.TelegramClient")
def test_official_bot_handles_null_telegram_id(mock_client_class):
    mock_client = MagicMock()
    mock_client_class.return_value = mock_client

    bot = OfficialBot()

    event = {
        "userId": 123,
        "username": "john",
        "telegramId": None,
        "device": "Phone",
        "platform": "Android",
        "ip": "1.2.3.4",
        "api": "mobile",
        "timestamp": "2024-01-01T00:00:00Z",
    }

    # Should not raise, should not call send_message
    bot._handle_update(event)
    mock_client.send_message.assert_not_called()


@patch.dict(os.environ, {"TELEGRAM_BOT_TOKEN": "test_token"})
@patch("wisp_bots.official_bot.TelegramClient")
def test_official_bot_sends_notification(mock_client_class):
    mock_client = MagicMock()
    mock_client_class.return_value = mock_client

    bot = OfficialBot()

    event = {
        "userId": 123,
        "username": "john",
        "telegramId": 987654321,
        "device": "iPhone",
        "platform": "iOS",
        "ip": "192.168.1.1",
        "city": "Moscow",
        "api": "mobile-api",
        "timestamp": "2024-01-15T10:30:00Z",
    }

    bot._handle_update(event)
    mock_client.send_message.assert_called_once()
    call_kwargs = mock_client.send_message.call_args[1]
    assert call_kwargs["chat_id"] == 987654321
    assert "john" in call_kwargs["text"]
