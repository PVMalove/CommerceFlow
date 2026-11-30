-- ==============================================================================
-- Миграция 003 (idempotent): Монотонные версии агрегатов, фильтрованные индексы
-- retention для Outbox/Inbox и per-table autovacuum/fillfactor тюнинг PostgreSQL 18.
-- Откат: 003_highload_versions_and_autovacuum_down.sql
-- ==============================================================================
DO $migration$
DECLARE
    partition_name text;
BEGIN
    PERFORM pg_advisory_xact_lock(692103, 3);

    -- 1. Монотонные версии агрегатов (не зависят от шарда, последовательности outbox и часов)
    ALTER TABLE inventory
        ADD COLUMN IF NOT EXISTS version bigint NOT NULL DEFAULT 1;

    ALTER TABLE reservations
        ADD COLUMN IF NOT EXISTS version bigint NOT NULL DEFAULT 1;

    -- 2. Индексы для пакетной очистки подтверждённых outbox и inbox записей
    CREATE INDEX IF NOT EXISTS ix_outbox_messages_published_retention
        ON outbox_messages (published_at, id)
        WHERE published_at IS NOT NULL;

    CREATE INDEX IF NOT EXISTS ix_outbox_messages_unpublished_age
        ON outbox_messages (occurred_at, id)
        WHERE published_at IS NULL;

    CREATE INDEX IF NOT EXISTS ix_inbox_messages_processed_at
        ON inbox_messages (processed_at);

    -- 3. Per-table autovacuum и fillfactor (HOT updates для горячих SKU)
    FOR partition_name IN
        SELECT c.relname
        FROM pg_inherits i
        JOIN pg_class c ON c.oid = i.inhrelid
        JOIN pg_class p ON p.oid = i.inhparent
        WHERE p.relname = 'inventory'
    LOOP
        EXECUTE format(
            'ALTER TABLE %I SET (
                fillfactor = 80,
                autovacuum_vacuum_scale_factor = 0.02,
                autovacuum_vacuum_threshold = 100,
                autovacuum_analyze_scale_factor = 0.01,
                autovacuum_analyze_threshold = 100
            )',
            partition_name
        );
    END LOOP;

    -- Если таблица inventory не партиционирована (например, в изолированной тестовой БД)
    IF (SELECT relkind FROM pg_class WHERE oid = 'inventory'::regclass) = 'r' THEN
        ALTER TABLE inventory SET (
            fillfactor = 80,
            autovacuum_vacuum_scale_factor = 0.02,
            autovacuum_vacuum_threshold = 100,
            autovacuum_analyze_scale_factor = 0.01,
            autovacuum_analyze_threshold = 100
        );
    END IF;

    ALTER TABLE reservations SET (
        fillfactor = 85,
        autovacuum_vacuum_scale_factor = 0.03,
        autovacuum_vacuum_threshold = 200,
        autovacuum_analyze_scale_factor = 0.02
    );

    ALTER TABLE reservation_lines SET (
        autovacuum_vacuum_scale_factor = 0.05,
        autovacuum_analyze_scale_factor = 0.02
    );

    ALTER TABLE outbox_messages SET (
        autovacuum_vacuum_scale_factor = 0.01,
        autovacuum_vacuum_threshold = 100,
        autovacuum_analyze_scale_factor = 0.01
    );

    ALTER TABLE inventory_audit_log SET (
        autovacuum_vacuum_insert_scale_factor = 0.05,
        autovacuum_analyze_scale_factor = 0.02
    );
END
$migration$;
