-- Вход через Telegram (бот): связывает аккаунт GoPing с telegram_id.
ALTER TABLE users ADD COLUMN telegram_id TEXT;

CREATE UNIQUE INDEX IF NOT EXISTS users_telegram_id_uq
    ON users (telegram_id)
    WHERE telegram_id IS NOT NULL;
