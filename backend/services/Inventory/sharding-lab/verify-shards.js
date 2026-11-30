// Run against the isolated lab router only. Demo IDs are repeatable.
const readModel = db.getSiblingDB("productsflow_inventory_read");
const now = new Date();
const fixtures = [
    {
        collection: readModel.inventory_stock_views,
        prefix: "10000000",
        fields: { quantity: 12, reserved: 7, available: 5 },
    },
    {
        collection: readModel.inventory_reservation_views,
        prefix: "20000000",
        fields: { status: "active", expires_at_utc: now, lines: [] },
    },
];

for (const { collection, prefix, fields } of fixtures) {
    const ids = Array.from({ length: 128 }, (_, index) =>
        `${prefix}-0000-0000-0000-${index.toString(16).padStart(12, "0")}`
    );
    collection.bulkWrite(ids.map(_id => ({
        updateOne: {
            filter: { _id },
            update: { $setOnInsert: { ...fields, projection_version: NumberLong("1"), updated_at_utc: now } },
            upsert: true,
        },
    })));

    const perShard = collection.aggregate([{ $collStats: { count: {} } }]).toArray();
    if (perShard.filter(shard => Number(shard.count) > 0).length !== 2) {
        throw new Error(`${collection.getName()} must contain documents on both shards`);
    }

    const winningPlan = collection.find({ _id: ids[0] }).explain("queryPlanner").queryPlanner.winningPlan;
    if (winningPlan.stage !== "SINGLE_SHARD" || winningPlan.shards.length !== 1) {
        throw new Error(`${collection.getName()} lookup did not target a single shard`);
    }

    printjson({
        collection: collection.getName(),
        distribution: perShard.map(({ shard, count }) => ({ shard, count })),
        lookup: winningPlan.stage,
    });
}
