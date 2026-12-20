"""Tests for TelegramClient."""

import os
import pytest
from unittest.mock import patch, MagicMock

from wisp_bots.client import TelegramClient


def test_client_requires_token():
    with pytest.raises(ValueError):
        TelegramClient(token=None)


def test_client_accepts_token_directly():
    client = TelegramClient(token="test_token_123")
    assert client.token == "test_token_123"


def test_client_accepts_token_from_env():
    with patch.dict(os.environ, {"TELEGRAM_BOT_TOKEN": "env_token_456"}):
        client = TelegramClient()
        assert client.token == "env_token_456"


@patch("requests.Session.post")
def test_send_message(mock_post):
    mock_response = MagicMock()
    mock_response.json.return_value = {"ok": True, "result": {"message_id": 1}}
    mock_response.raise_for_status.return_value = None
    mock_post.return_value = mock_response

    client = TelegramClient(token="test_token")
    result = client.send_message(chat_id=12345, text="Hello!")

    assert result == {"message_id": 1}
    mock_post.assert_called_once()
    call_args = mock_post.call_args
    assert "sendMessage" in call_args[0][0]
    assert call_args[1]["json"]["chat_id"] == 12345
    assert call_args[1]["json"]["text"] == "Hello!"


@patch("requests.Session.post")
def test_get_me(mock_post):
    mock_response = MagicMock()
    mock_response.json.return_value = {
        "ok": True,
        "result": {"id": 123, "username": "test_bot", "is_bot": True},
    }
    mock_response.raise_for_status.return_value = None
    mock_post.return_value = mock_response

    client = TelegramClient(token="test_token")
    result = client.get_me()

    assert result["username"] == "test_bot"
    assert result["is_bot"] is True
