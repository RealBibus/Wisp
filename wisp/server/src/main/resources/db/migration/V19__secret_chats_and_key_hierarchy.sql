CREATE TABLE IF NOT EXISTS user_keks (
    user_id     TEXT PRIMARY KEY,
    wrapped_kek TEXT    NOT NULL,
    updated_at  INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS chat_keys (
    chat_id     TEXT NOT NULL,
    user_id     TEXT NOT NULL,
    wrapped_key TEXT NOT NULL,
    created_at  INTEGER NOT NULL,
    PRIMARY KEY (chat_id, user_id)
);
