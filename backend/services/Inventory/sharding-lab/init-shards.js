const admin = db.getSiblingDB("admin");
const currentShards = admin.runCommand({ listShards: 1 }).shards;
for (const address of ["inventory-a/mongo-shard-a:27017", "inventory-b/mongo-shard-b:27017"]) {
    const name = address.split("/")[0];
    if (!currentShards.some(shard => shard._id === name)) {
        admin.runCommand({ addShard: address, name });
    }
}

for (const collectionName of ["inventory_stock_views", "inventory_reservation_views"]) {
    admin.runCommand({
        shardCollection: `productsflow_inventory_read.${collectionName}`,
        key: { _id: "hashed" },
    });
}
