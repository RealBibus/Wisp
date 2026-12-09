-- Расшифровка голосовых сообщений: сохранённые тексты и лексикон
-- самообучающейся модели (kNN-шаблоны "признаки -> текст").
CREATE TABLE IF NOT EXISTS voice_transcripts (
    message_id TEXT PRIMARY KEY,
    text       TEXT NOT NULL,
    source     TEXT NOT NULL DEFAULT 'auto',
    updated_at INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS voice_lexicon (
    id         TEXT PRIMARY KEY,
    embedding  TEXT NOT NULL,
    text       TEXT NOT NULL,
    hits       INTEGER NOT NULL DEFAULT 1,
    created_at INTEGER NOT NULL
);
