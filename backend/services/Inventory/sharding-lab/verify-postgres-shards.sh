#!/bin/sh
set -eu

low_id=10000000-1010-0000-0000-000000000001
high_id=80000000-0000-0000-0000-000000000000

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
            echo "Expected $expected from $1. Check replication subscriptions." >&2
            exit 1
        fi
        sleep 1
    done
}

query postgres -v low_id="$low_id" -v high_id="$high_id" <<'SQL'
INSERT INTO public.inventory (product_id, quantity, reserved)
VALUES (:'low_id', 12, 7), (:'high_id', 20, 10)
ON CONFLICT (product_id) DO UPDATE
SET quantity = EXCLUDED.quantity, reserved = EXCLUDED.reserved;
SQL

fixture_sql="SELECT product_id || ':' || quantity || ':' || reserved FROM public.inventory
             WHERE product_id IN ('$low_id', '$high_id')"
wait_for_result "$low_id:12:7" postgres-shard-low -c "$fixture_sql"
wait_for_result "$high_id:20:10" postgres-shard-high -c "$fixture_sql"

query postgres -v low_id="$low_id" -v high_id="$high_id" <<'SQL'
UPDATE public.inventory SET reserved = 8 WHERE product_id = :'low_id';
DELETE FROM public.inventory WHERE product_id = :'high_id';
SQL
wait_for_result "$low_id:12:8" postgres-shard-low -c "$fixture_sql"
wait_for_result "" postgres-shard-high -c "$fixture_sql"

query postgres -v high_id="$high_id" <<'SQL'
INSERT INTO public.inventory (product_id, quantity, reserved) VALUES (:'high_id', 21, 10);
SQL

logical_query="SELECT product_id || ':' || quantity || ':' || reserved FROM inventory_shards.stock
               WHERE product_id IN ('$low_id', '$high_id') ORDER BY product_id"
expected=$(printf '%s\n%s' "$low_id:12:8" "$high_id:21:10")
wait_for_result "$expected" postgres -c "$logical_query"
plan=$(query postgres -c "EXPLAIN (VERBOSE, COSTS OFF) SELECT * FROM inventory_shards.stock WHERE product_id = '$low_id'")
printf '%s\n' "$plan" | grep 'Foreign Scan on inventory_shards.stock_low' >/dev/null
if printf '%s\n' "$plan" | grep -q 'stock_high'; then
    echo 'Point lookup unexpectedly queried both shards' >&2
    exit 1
fi

printf '%s\n' "$plan"
echo 'Verified disjoint shard placement and replication of INSERT, UPDATE and DELETE.'
