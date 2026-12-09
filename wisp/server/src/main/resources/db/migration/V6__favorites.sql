

ALTER TABLE chats ADD COLUMN owner_id TEXT;

CREATE UNIQUE INDEX IF NOT EXISTS chats_favorites_owner_idx
    ON chats (owner_id)
    WHERE kind = 'favorites';
