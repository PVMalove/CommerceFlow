const replicaSets = [
    { name: "inventory-config", host: "mongo-config", configServer: true },
    { name: "inventory-a", host: "mongo-shard-a", configServer: false },
    { name: "inventory-b", host: "mongo-shard-b", configServer: false },
];

for (const replicaSet of replicaSets) {
    const address = `${replicaSet.host}:27017`;
    const admin = new Mongo(`mongodb://${address}/?directConnection=true`).getDB("admin");
    let initialized = true;
    try {
        admin.runCommand({ replSetGetStatus: 1 });
    } catch (error) {
        if (error.codeName !== "NotYetInitialized") {
            throw error;
        }
        initialized = false;
    }

    if (!initialized) {
        const config = { _id: replicaSet.name, members: [{ _id: 0, host: address }] };
        if (replicaSet.configServer) {
            config.configsvr = true;
        }
        admin.runCommand({ replSetInitiate: config });
    }

    const deadline = Date.now() + 60_000;
    while (admin.runCommand({ hello: 1 }).isWritablePrimary !== true) {
        if (Date.now() >= deadline) {
            throw new Error(`${replicaSet.name} did not elect a primary`);
        }
        sleep(1000);
    }
}
