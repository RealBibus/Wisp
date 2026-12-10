CREATE TABLE IF NOT EXISTS ignis_identity (
    user_id     TEXT PRIMARY KEY,
    x25519_pub  TEXT    NOT NULL,
    xwing_pub   TEXT    NOT NULL,
    updated_at  INTEGER NOT NULL
);
