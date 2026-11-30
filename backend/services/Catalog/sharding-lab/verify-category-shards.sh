#!/bin/sh
set -eu

product_id=14000000-0000-0000-0000-000000000001
tenant_id=14000000-0000-0000-0000-000000000010

query() {
    server=$1
    shift
    psql -XAt -h "$server" -v ON_ERROR_STOP=1 "$@"
}

wait_for_result() {
    expected=$1
    shift
    remaining=60
    while [ "$(query "$@")" != "$expected" ]; do
        remaining=$((remaining - 1))
        if [ "$remaining" -eq 0 ]; then
            echo "Expected '$expected' from $1. Check the logical replication subscriptions." >&2
            exit 1
        fi
        sleep 1
    done
}

query postgres -v product_id="$product_id" -v tenant_id="$tenant_id" <<'SQL'
INSERT INTO public.catalog_product_cards
    (product_id, tenant_id, name, description, price, category, status, created_at_utc, owner_id, owner_role, owner_is_active)
VALUES (:'product_id', :'tenant_id', 'Demo', 'Category sharding exercise', 10, 'electronics',
        'active', now(), '14000000-0000-0000-0000-000000000020', 'user', true)
ON CONFLICT (product_id) DO UPDATE SET category = EXCLUDED.category, price = EXCLUDED.price;
SQL

local_card="SELECT category || ':' || price || ':' || tableoid::regclass FROM public.catalog_product_cards
            WHERE product_id = '$product_id'"
wait_for_result 'electronics:10.00:catalog_cards_electronics' postgres-featured -c "$local_card"
wait_for_result '' postgres-other -c "$local_card"

query postgres -c "UPDATE public.catalog_product_cards SET category = 'books' WHERE product_id = '$product_id'"
wait_for_result 'books:10.00:catalog_cards_books' postgres-featured -c "$local_card"

query postgres -c "UPDATE public.catalog_product_cards SET category = 'clothing', price = 12 WHERE product_id = '$product_id'"
wait_for_result '' postgres-featured -c "$local_card"
wait_for_result 'clothing:12.00:catalog_cards_clothing' postgres-other -c "$local_card"

# Execute with the projection schema first, as a read-only consumer would.
routed_card="SET search_path = catalog_category_shards,public;
    SELECT category || ':' || price FROM catalog_product_cards
    WHERE tenant_id = '$tenant_id' AND status = 'active' AND category = 'clothing' AND product_id = '$product_id'"
wait_for_result 'clothing:12.00' postgres -q -c "$routed_card"

plan=$(query postgres -c "EXPLAIN (VERBOSE, COSTS OFF) SELECT product_id FROM catalog_category_shards.catalog_product_cards WHERE category = 'clothing'")
printf '%s\n' "$plan" | grep -F 'Foreign Scan on catalog_category_shards.cards_other' >/dev/null
if printf '%s\n' "$plan" | grep -q 'cards_featured'; then
    echo 'The category lookup unexpectedly targeted both shards' >&2
    exit 1
fi

query postgres -c "DELETE FROM public.catalog_product_cards WHERE product_id = '$product_id'"
wait_for_result '' postgres-other -c "$local_card"

printf '%s\n' "$plan"
echo 'Verified category pruning, movement within one shard, movement between shards and replicated deletion.'
