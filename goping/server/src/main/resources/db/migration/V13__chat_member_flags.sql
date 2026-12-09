-- Флаги участника чата: закрепление чата вверху списка и заглушение
-- (без уведомлений и без звонков). Хранятся на сервере, поэтому
-- синхронизируются между устройствами аккаунта.
ALTER TABLE chat_members ADD COLUMN pinned_at INTEGER;
ALTER TABLE chat_members ADD COLUMN muted_at INTEGER;
