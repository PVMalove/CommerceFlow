#!/bin/sh
set -eu

psql -X -h postgres -v ON_ERROR_STOP=1 <<'SQL'
BEGIN;
-- The publication filter uses category. The product_id primary key alone cannot supply its old value.
ALTER TABLE public.catalog_product_cards REPLICA IDENTITY FULL;

SELECT $publication$
    CREATE PUBLICATION catalog_featured FOR TABLE public.catalog_product_cards
    WHERE (category = 'books' OR category = 'electronics')
    WITH (publish = 'insert, update, delete')
    $publication$
WHERE NOT EXISTS (SELECT FROM pg_publication WHERE pubname = 'catalog_featured')
\gexec

SELECT $publication$
    CREATE PUBLICATION catalog_other FOR TABLE public.catalog_product_cards
    WHERE (category <> 'books' AND category <> 'electronics')
    WITH (publish = 'insert, update, delete')
    $publication$
WHERE NOT EXISTS (SELECT FROM pg_publication WHERE pubname = 'catalog_other')
\gexec
COMMIT;
SQL

pg_dump -h postgres --schema-only --table=public.catalog_product_cards --no-owner --no-privileges > /tmp/catalog-card-schema.sql

for shard in featured other; do
    shard_host="postgres-$shard"
    if [ "$(psql -XAt -h "$shard_host" -v ON_ERROR_STOP=1 -c "SELECT to_regclass('public.catalog_product_cards') IS NOT NULL")" = f ]; then
        psql -X -h "$shard_host" -v ON_ERROR_STOP=1 -1 -f /tmp/catalog-card-schema.sql
    fi

    psql -X -h "$shard_host" -v ON_ERROR_STOP=1 -v shard="$shard" <<'SQL'
BEGIN;
DO $partition$
BEGIN
    IF (SELECT relkind FROM pg_class WHERE oid = 'public.catalog_product_cards'::regclass) = 'p' THEN
        RETURN;
    END IF;

    IF EXISTS (SELECT 1 FROM public.catalog_product_cards) THEN
        RAISE EXCEPTION 'Initialize Catalog category sharding on an empty subscriber';
    END IF;

    ALTER TABLE public.catalog_product_cards RENAME TO catalog_product_cards_template;
    CREATE TABLE public.catalog_product_cards (
        LIKE public.catalog_product_cards_template INCLUDING DEFAULTS INCLUDING CONSTRAINTS,
        PRIMARY KEY (category, product_id)
    ) PARTITION BY LIST (category);
    DROP TABLE public.catalog_product_cards_template;
END
$partition$;

SELECT :'shard' = 'featured' AS featured
\gset
\if :featured
CREATE TABLE IF NOT EXISTS public.catalog_cards_books PARTITION OF public.catalog_product_cards FOR VALUES IN ('books');
CREATE TABLE IF NOT EXISTS public.catalog_cards_electronics PARTITION OF public.catalog_product_cards FOR VALUES IN ('electronics');
\else
CREATE TABLE IF NOT EXISTS public.catalog_cards_clothing PARTITION OF public.catalog_product_cards FOR VALUES IN ('clothing');
CREATE TABLE IF NOT EXISTS public.catalog_cards_other PARTITION OF public.catalog_product_cards DEFAULT;
SELECT $constraint$
    ALTER TABLE public.catalog_cards_other ADD CONSTRAINT catalog_cards_other_category_check
    CHECK (category NOT IN ('books', 'electronics'))
    $constraint$
WHERE NOT EXISTS (
    SELECT FROM pg_constraint WHERE conrelid = 'public.catalog_cards_other'::regclass
    AND conname = 'catalog_cards_other_category_check'
)
\gexec
\endif
COMMIT;

SELECT format($subscription$
    CREATE SUBSCRIPTION %I CONNECTION
        'host=postgres dbname=catalog_lab user=catalog_lab password=catalog_lab connect_timeout=5'
    PUBLICATION %I
    $subscription$, 'catalog_' || :'shard', 'catalog_' || :'shard')
WHERE NOT EXISTS (SELECT FROM pg_subscription WHERE subname = 'catalog_' || :'shard')
\gexec
SQL
done

psql -X -h postgres -v ON_ERROR_STOP=1 <<'SQL'
BEGIN;
CREATE EXTENSION IF NOT EXISTS postgres_fdw;
CREATE SCHEMA IF NOT EXISTS catalog_category_shards;

CREATE SERVER IF NOT EXISTS catalog_featured FOREIGN DATA WRAPPER postgres_fdw
    OPTIONS (host 'postgres-featured', dbname 'catalog_lab', connect_timeout '5', updatable 'false', truncatable 'false');
CREATE SERVER IF NOT EXISTS catalog_other FOREIGN DATA WRAPPER postgres_fdw
    OPTIONS (host 'postgres-other', dbname 'catalog_lab', connect_timeout '5', updatable 'false', truncatable 'false');

CREATE USER MAPPING IF NOT EXISTS FOR CURRENT_USER SERVER catalog_featured
    OPTIONS (user 'catalog_lab', password 'catalog_lab');
CREATE USER MAPPING IF NOT EXISTS FOR CURRENT_USER SERVER catalog_other
    OPTIONS (user 'catalog_lab', password 'catalog_lab');

CREATE TABLE IF NOT EXISTS catalog_category_shards.catalog_product_cards (
    LIKE public.catalog_product_cards
) PARTITION BY LIST (category);
CREATE FOREIGN TABLE IF NOT EXISTS catalog_category_shards.cards_featured
    PARTITION OF catalog_category_shards.catalog_product_cards FOR VALUES IN ('books', 'electronics')
    SERVER catalog_featured OPTIONS (schema_name 'public', table_name 'catalog_product_cards');
CREATE FOREIGN TABLE IF NOT EXISTS catalog_category_shards.cards_other
    PARTITION OF catalog_category_shards.catalog_product_cards DEFAULT
    SERVER catalog_other OPTIONS (schema_name 'public', table_name 'catalog_product_cards');
COMMIT;
SQL
