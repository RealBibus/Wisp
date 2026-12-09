-- Длительность заглушения: до какого момента чат замьючен
-- (NULL при активном мьюте = навсегда).
ALTER TABLE chat_members ADD COLUMN muted_until INTEGER;
