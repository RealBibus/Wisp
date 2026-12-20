"""Tests for decorator-based handlers."""

import pytest

from wisp_bots.handlers import (
    on_message,
    on_command,
    dispatch_update,
    get_registered_commands,
    _message_handlers,
    _command_handlers,
)


@pytest.fixture(autouse=True)
def clean_registry():
    """Clear handler registries before each test."""
    _message_handlers.clear()
    _command_handlers.clear()
    yield
    _message_handlers.clear()
    _command_handlers.clear()


def test_on_message_registers_handler():
    @on_message
    def handler(update, client):
        pass

    assert len(_message_handlers) == 1
    assert _message_handlers[0] == handler


def test_on_command_registers_handler():
    @on_command("start")
    def handler(update, client):
        pass

    assert "start" in _command_handlers
    assert _command_handlers["start"] == handler


def test_dispatch_update_calls_command_handler():
    called = []

    @on_command("start")
    def handle_start(update, client):
        called.append(("start", update))

    update = {
        "message": {
            "text": "/start",
            "entities": [{"type": "bot_command", "offset": 0, "length": 6}],
        }
    }
    dispatch_update(update, client=None)

    assert len(called) == 1
    assert called[0][0] == "start"


def test_dispatch_update_calls_message_handler():
    called = []

    @on_message
    def handle_msg(update, client):
        called.append(update)

    update = {"message": {"text": "hello world"}}
    dispatch_update(update, client=None)

    assert len(called) == 1
    assert called[0] == update


def test_dispatch_update_ignores_non_message():
    called = []

    @on_message
    def handle_msg(update, client):
        called.append(update)

    update = {"update_id": 1}  # No message field
    dispatch_update(update, client=None)

    assert len(called) == 0


def test_get_registered_commands():
    @on_command("start")
    def h1(update, client):
        pass

    @on_command("help")
    def h2(update, client):
        pass

    commands = get_registered_commands()
    assert "start" in commands
    assert "help" in commands
    assert len(commands) == 2
