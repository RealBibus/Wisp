

CREATE TABLE IF NOT EXISTS messages (
    id         TEXT PRIMARY KEY,
    chat_id    TEXT    NOT NULL REFERENCES chats (id) ON DELETE CASCADE,
    sender_id  TEXT    NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    ciphertext TEXT    NOT NULL,
    nonce      TEXT    NOT NULL,
    mac        TEXT    NOT NULL,
    algorithm  TEXT    NOT NULL,
    created_at INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS messages_chat_idx
    ON messages (chat_id, created_at, id);

CREATE INDEX IF NOT EXISTS messages_sender_idx
    ON messages (sender_id);
