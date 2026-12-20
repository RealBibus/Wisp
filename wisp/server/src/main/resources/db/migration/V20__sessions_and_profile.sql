ALTER TABLE refresh_tokens ADD COLUMN device TEXT NOT NULL DEFAULT '';
ALTER TABLE refresh_tokens ADD COLUMN platform TEXT NOT NULL DEFAULT '';
ALTER TABLE refresh_tokens ADD COLUMN city TEXT;
ALTER TABLE refresh_tokens ADD COLUMN last_seen_at INTEGER;

UPDATE refresh_tokens SET last_seen_at = created_at WHERE last_seen_at IS NULL;

ALTER TABLE users ADD COLUMN birth_date TEXT;
ALTER TABLE users ADD COLUMN show_birth_date INTEGER NOT NULL DEFAULT 0;
