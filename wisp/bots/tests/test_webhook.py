"""Tests for webhook handling."""

import json
import pytest
from unittest.mock import patch

from wisp_bots.webhook import WebhookHandler, verify_secret


def test_verify_secret_empty_expected():
    assert verify_secret(None, "") is True
    assert verify_secret("anything", "") is True


def test_verify_secret_match():
    assert verify_secret("my_secret", "my_secret") is True


def test_verify_secret_mismatch():
    assert verify_secret("wrong", "my_secret") is False
    assert verify_secret(None, "my_secret") is False


def test_webhook_handler_processes_valid_update():
    received_updates = []
    handler = WebhookHandler(secret="test_secret")
    handler.on_update(lambda u: received_updates.append(u))

    update = {"update_id": 1, "message": {"text": "hello"}}
    handler.process_update(update)

    assert len(received_updates) == 1
    assert received_updates[0] == update


def test_webhook_handler_wsgi_valid_request():
    import io

    handler = WebhookHandler(secret="test_secret")
    received = []
    handler.on_update(lambda u: received.append(u))

    body = json.dumps({"update_id": 1}).encode()
    environ = {
        "REQUEST_METHOD": "POST",
        "CONTENT_LENGTH": str(len(body)),
        "HTTP_X_TELEGRAM_BOT_API_SECRET_TOKEN": "test_secret",
        "wsgi.input": io.BytesIO(body),
    }

    status_headers = {}
    def start_response(status, headers):
        status_headers["status"] = status

    result = handler(environ, start_response)

    assert status_headers["status"] == "200 OK"
    assert result == [b"OK"]
    assert len(received) == 1


def test_webhook_handler_wsgi_invalid_secret():
    import io

    handler = WebhookHandler(secret="test_secret")

    body = json.dumps({"update_id": 1}).encode()
    environ = {
        "REQUEST_METHOD": "POST",
        "CONTENT_LENGTH": str(len(body)),
        "HTTP_X_TELEGRAM_BOT_API_SECRET_TOKEN": "wrong_secret",
        "wsgi.input": io.BytesIO(body),
    }

    status_headers = {}
    def start_response(status, headers):
        status_headers["status"] = status

    result = handler(environ, start_response)

    assert status_headers["status"] == "403 Forbidden"
    assert result == [b"Forbidden"]


def test_webhook_handler_wsgi_invalid_json():
    import io

    handler = WebhookHandler(secret="test_secret")

    body = b"not valid json"
    environ = {
        "REQUEST_METHOD": "POST",
        "CONTENT_LENGTH": str(len(body)),
        "HTTP_X_TELEGRAM_BOT_API_SECRET_TOKEN": "test_secret",
        "wsgi.input": io.BytesIO(body),
    }

    status_headers = {}
    def start_response(status, headers):
        status_headers["status"] = status

    result = handler(environ, start_response)

    assert status_headers["status"] == "400 Bad Request"
