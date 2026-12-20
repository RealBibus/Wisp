ALTER TABLE users ADD COLUMN is_admin INTEGER NOT NULL DEFAULT 0;

CREATE TABLE IF NOT EXISTS service_toggles (
    service    TEXT PRIMARY KEY,
    enabled    INTEGER NOT NULL DEFAULT 1,
    updated_at INTEGER NOT NULL
);

INSERT OR IGNORE INTO service_toggles (service, enabled, updated_at) VALUES
    ('login_telegram', 1, 0),
    ('login_github', 1, 0),
    ('login_server_token', 1, 0),
    ('send_messages', 1, 0),
    ('send_media', 1, 0),
    ('edit_profile', 1, 0),
    ('create_bots', 1, 0),
    ('wallgen', 1, 0);
