CREATE TABLE IF NOT EXISTS wallpapers (
    id            TEXT PRIMARY KEY,
    owner_id      TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    title         TEXT NOT NULL,
    settings_json TEXT NOT NULL DEFAULT '{}',
    thumbnail_data TEXT NOT NULL,
    created_at    INTEGER NOT NULL,
    downloads     INTEGER NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS wallpapers_created_idx ON wallpapers (created_at DESC);
CREATE INDEX IF NOT EXISTS wallpapers_owner_idx ON wallpapers (owner_id);
