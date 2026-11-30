#!/bin/sh
set -eu

# Bootstrap after Inventory Migrator. These credentials are for the isolated lab.
psql -X -h postgres -v ON_ERROR_STOP=1 <<'SQL'
BEGIN;
SELECT 'CREATE PUBLICATION inventory_low FOR TABLE public.inventory
        WHERE (product_id < ''80000000-0000-0000-0000-000000000000''::uuid)
        WITH (publish_via_partition_root = true, publish = ''insert, update, delete'')'
WHERE NOT EXISTS (SELECT FROM pg_publication WHERE pubname = 'inventory_low')
\gexec
SELECT 'CREATE PUBLICATION inventory_high FOR TABLE public.inventory
        WHERE (product_id >= ''80000000-0000-0000-0000-000000000000''::uuid)
        WITH (publish_via_partition_root = true, publish = ''insert, update, delete'')'
WHERE NOT EXISTS (SELECT FROM pg_publication WHERE pubname = 'inventory_high')
\gexec
COMMIT;
SQL

for shard in low high; do
    comparison='<'
    if [ "$shard" = high ]; then
        comparison='>='
    fi

    # CREATE SUBSCRIPTION must run outside a transaction when creating a remote slot.
    psql -X -h "postgres-shard-$shard" -v ON_ERROR_STOP=1 -v shard="$shard" -v comparison="$comparison" <<'SQL'
CREATE TABLE IF NOT EXISTS public.inventory (
    product_id uuid PRIMARY KEY,
    quantity integer NOT NULL,
    reserved integer NOT NULL,
    CHECK (0 <= reserved AND reserved <= quantity),
    CHECK (product_id :comparison '80000000-0000-0000-0000-000000000000'::uuid)
);

SELECT format($statement$
    CREATE SUBSCRIPTION %I CONNECTION
        'host=postgres dbname=inventory_lab user=inventory_lab password=inventory_lab connect_timeout=5'
    PUBLICATION %I
    $statement$, 'inventory_' || :'shard', 'inventory_' || :'shard')
WHERE NOT EXISTS (
    SELECT FROM pg_subscription WHERE subname = 'inventory_' || :'shard'
)
\gexec
SQL
done

psql -X -h postgres -v ON_ERROR_STOP=1 <<'SQL'
BEGIN;
CREATE EXTENSION IF NOT EXISTS postgres_fdw;
CREATE SCHEMA IF NOT EXISTS inventory_shards;

CREATE SERVER IF NOT EXISTS inventory_low FOREIGN DATA WRAPPER postgres_fdw
    OPTIONS (host 'postgres-shard-low', dbname 'inventory_lab', connect_timeout '5', updatable 'false', truncatable 'false');
CREATE SERVER IF NOT EXISTS inventory_high FOREIGN DATA WRAPPER postgres_fdw
    OPTIONS (host 'postgres-shard-high', dbname 'inventory_lab', connect_timeout '5', updatable 'false', truncatable 'false');

CREATE USER MAPPING IF NOT EXISTS FOR CURRENT_USER SERVER inventory_low
    OPTIONS (user 'inventory_lab', password 'inventory_lab');
CREATE USER MAPPING IF NOT EXISTS FOR CURRENT_USER SERVER inventory_high
    OPTIONS (user 'inventory_lab', password 'inventory_lab');

CREATE TABLE IF NOT EXISTS inventory_shards.stock (
    product_id uuid NOT NULL,
    quantity integer NOT NULL,
    reserved integer NOT NULL
) PARTITION BY RANGE (product_id);

CREATE FOREIGN TABLE IF NOT EXISTS inventory_shards.stock_low PARTITION OF inventory_shards.stock
    FOR VALUES FROM (MINVALUE) TO ('80000000-0000-0000-0000-000000000000')
    SERVER inventory_low OPTIONS (schema_name 'public', table_name 'inventory');
CREATE FOREIGN TABLE IF NOT EXISTS inventory_shards.stock_high PARTITION OF inventory_shards.stock
    FOR VALUES FROM ('80000000-0000-0000-0000-000000000000') TO (MAXVALUE)
    SERVER inventory_high OPTIONS (schema_name 'public', table_name 'inventory');
COMMIT;
SQL
