ALTER TABLE user_bots RENAME TO legacy_telegram_bots;

CREATE TABLE user_bots (
    id           TEXT PRIMARY KEY,
    user_id      TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    bot_user_id  TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    name         TEXT NOT NULL,
    description  TEXT NOT NULL DEFAULT '',
    api_key_hash TEXT NOT NULL,
    created_at   INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS user_bots_owner_idx ON user_bots (user_id);
CREATE UNIQUE INDEX IF NOT EXISTS user_bots_bot_user_uq ON user_bots (bot_user_id);
