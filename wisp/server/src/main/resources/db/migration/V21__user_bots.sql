CREATE TABLE IF NOT EXISTS user_bots (
    id                 TEXT PRIMARY KEY,
    user_id            TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    name               TEXT NOT NULL,
    username           TEXT,
    telegram_id        TEXT NOT NULL,
    token_encrypted    TEXT NOT NULL,
    webhook_secret_hash TEXT NOT NULL,
    created_at         INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS user_bots_user_idx ON user_bots (user_id);
