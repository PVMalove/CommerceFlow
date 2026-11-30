-- Inventory is owned by this database. Serialize conversion and keep the copy and swap atomic.
DO $migration$
DECLARE
    partition_number integer;
BEGIN
    PERFORM pg_advisory_xact_lock(692103, 2);

    IF (SELECT relkind FROM pg_class WHERE oid = 'inventory'::regclass) = 'p' THEN
        RETURN;
    END IF;

    LOCK TABLE inventory IN ACCESS EXCLUSIVE MODE;
    ALTER TABLE inventory RENAME TO inventory_unpartitioned;
    ALTER TABLE inventory_unpartitioned RENAME CONSTRAINT inventory_pkey TO inventory_unpartitioned_pkey;

    CREATE TABLE inventory (
        LIKE inventory_unpartitioned INCLUDING DEFAULTS INCLUDING CONSTRAINTS,
        CONSTRAINT inventory_pkey PRIMARY KEY (product_id)
    ) PARTITION BY HASH (product_id);

    FOR partition_number IN 0..7 LOOP
        EXECUTE format(
            'CREATE TABLE %I PARTITION OF inventory FOR VALUES WITH (MODULUS 8, REMAINDER %s)',
            'inventory_p' || partition_number, partition_number
        );
    END LOOP;

    INSERT INTO inventory (product_id, quantity, reserved)
    SELECT product_id, quantity, reserved FROM inventory_unpartitioned;

    DROP TABLE inventory_unpartitioned;
END
$migration$;
