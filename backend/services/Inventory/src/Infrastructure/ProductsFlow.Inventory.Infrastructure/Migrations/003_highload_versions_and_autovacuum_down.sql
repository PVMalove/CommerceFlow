-- ==============================================================================
-- Откат миграции 003: сброс per-table autovacuum/fillfactor и индексов retention.
-- Колонки version сохраняются (безопасный откат без потери данных).
-- ==============================================================================
DO $rollback$
DECLARE
    partition_name text;
BEGIN
    PERFORM pg_advisory_xact_lock(692103, 3);

    DROP INDEX IF EXISTS ix_outbox_messages_published_retention;
    DROP INDEX IF EXISTS ix_outbox_messages_unpublished_age;
    DROP INDEX IF EXISTS ix_inbox_messages_processed_at;

    FOR partition_name IN
        SELECT c.relname
        FROM pg_inherits i
        JOIN pg_class c ON c.oid = i.inhrelid
        JOIN pg_class p ON p.oid = i.inhparent
        WHERE p.relname = 'inventory'
    LOOP
        EXECUTE format(
            'ALTER TABLE %I RESET (
                fillfactor,
                autovacuum_vacuum_scale_factor,
                autovacuum_vacuum_threshold,
                autovacuum_analyze_scale_factor,
                autovacuum_analyze_threshold
            )',
            partition_name
        );
    END LOOP;

    IF (SELECT relkind FROM pg_class WHERE oid = 'inventory'::regclass) = 'r' THEN
        ALTER TABLE inventory RESET (
            fillfactor,
            autovacuum_vacuum_scale_factor,
            autovacuum_vacuum_threshold,
            autovacuum_analyze_scale_factor,
            autovacuum_analyze_threshold
        );
    END IF;

    ALTER TABLE reservations RESET (
        fillfactor,
        autovacuum_vacuum_scale_factor,
        autovacuum_vacuum_threshold,
        autovacuum_analyze_scale_factor
    );

    ALTER TABLE reservation_lines RESET (
        autovacuum_vacuum_scale_factor,
        autovacuum_analyze_scale_factor
    );

    ALTER TABLE outbox_messages RESET (
        autovacuum_vacuum_scale_factor,
        autovacuum_vacuum_threshold,
        autovacuum_analyze_scale_factor
    );

    ALTER TABLE inventory_audit_log RESET (
        autovacuum_vacuum_insert_scale_factor,
        autovacuum_analyze_scale_factor
    );
END
$rollback$;
