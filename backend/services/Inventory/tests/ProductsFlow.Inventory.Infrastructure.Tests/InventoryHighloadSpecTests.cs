using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using ProductsFlow.Inventory.Domain.DomainEvents;
using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.Enums;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Inventory.Host.OutboxWorker;
using ProductsFlow.Inventory.Host.ReadModelWorker;
using ProductsFlow.Inventory.Messaging.Kafka;
using ProductsFlow.Inventory.Persistence.Postgres;
using ProductsFlow.Inventory.ReadModel.MongoDb;
using ProductsFlow.Inventory.Sagas;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.Kafka.Serialization;
using Xunit;

namespace ProductsFlow.Inventory.Infrastructure.Tests;

/// <summary>
/// Комплексные тесты нагрузочной готовности Inventory по <c>docs/architecture/inventory-highload-spec.md</c> (§2–§5):
/// монотонные версии агрегатов, закрытие разрыва проекции остатков, частичная фиксация и метрики Outbox,
/// классификация poison-pill vs transient в Kafka, MongoDB durability/freshness и версионированный роутер шардов.
/// </summary>
public sealed class InventoryHighloadSpecTests
{
    /// <summary>
    /// Проверяет, что события остатков и резервов включают монотонную версию <c>projection_version</c> в payload.
    /// </summary>
    [Fact]
    public void InventoryAdjusted_And_ReservationEvent_Emit_ProjectionVersion_When_Positive()
    {
        var now = DateTimeOffset.Parse("2026-11-30T10:00:00Z");
        var productId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var adjusted = new InventoryAdjusted(productId, 0, 50, 12, now).WithProjectionVersion(7);
        var adjustedPayload = adjusted.ToPayload();
        Assert.Equal(50, adjustedPayload["quantity_after"]);
        Assert.Equal(12, adjustedPayload["reserved_after"]);
        Assert.Equal(7L, adjustedPayload["projection_version"]);

        var line = ReservationLine.Create(Guid.NewGuid(), productId, 3, ReservationLineStatus.Confirmed).Value;
        var resEvent = new ReservationEvent(
            InventoryEventType.ReservationCreated,
            orderId,
            now,
            now.AddMinutes(15),
            [line],
            []).WithProjectionVersion(4);
        var resPayload = resEvent.ToPayload();
        Assert.Equal(4L, resPayload["projection_version"]);
    }

    /// <summary>
    /// Проверяет приоритет явной версии агрегата над legacy <c>outbox_id</c> и меткой времени события.
    /// </summary>
    [Fact]
    public void ReadModel_ResolveProjectionVersion_Prefers_Explicit_Aggregate_Version_Over_OutboxId_And_Timestamp()
    {
        var occurredAt = DateTimeOffset.Parse("2026-11-30T10:00:00Z");

        using var withExplicit = JsonDocument.Parse("""{"outbox_id":999,"projection_version":42}""");
        Assert.Equal(42L, InventoryReadModelKafkaEventHandler.ResolveProjectionVersion(withExplicit.RootElement, occurredAt));

        using var legacyOutbox = JsonDocument.Parse("""{"outbox_id":999}""");
        Assert.Equal(999L, InventoryReadModelKafkaEventHandler.ResolveProjectionVersion(legacyOutbox.RootElement, occurredAt));

        using var fallbackTs = JsonDocument.Parse("""{"product_id":"11111111-1111-1111-1111-111111111111"}""");
        Assert.Equal(
            occurredAt.ToUnixTimeMilliseconds(),
            InventoryReadModelKafkaEventHandler.ResolveProjectionVersion(fallbackTs.RootElement, occurredAt));
    }

    /// <summary>
    /// Проверяет, что poison-pill payload уходит в DLQ с фиксацией offset, а временный сбой зависимости не продвигает offset.
    /// </summary>
    [Fact]
    public async Task KafkaProcessor_Routes_InvalidPayload_To_Dlq_And_CommitsOffset_But_Rethrows_Transient_Error()
    {
        var dlqCalls = new List<(string Topic, string Reason)>();
        var producer = new FakeInventoryEventProducer((topic, reason) => dlqCalls.Add((topic, reason)));
        using var metrics = new InventoryKafkaMetrics();
        var processor = new InventoryKafkaEventProcessor(producer, metrics);

        var envelope = new KafkaEnvelope(
            Guid.NewGuid(),
            InventoryEventType.StockAdjusted.Name,
            Guid.NewGuid().ToString("D"),
            """{"product_id":"not-a-guid"}""",
            DateTimeOffset.UtcNow);
        var validMessage = KafkaMessageCodec.Encode(envelope);

        var poisonHandler = new DelegateKafkaHandler(_ =>
            throw new InventoryInvalidPayloadException("invalid_product_id", "bad guid"));
        var canCommitPoison = await processor.ProcessAsync("productsflow.inventory.events.v1", validMessage, poisonHandler);
        Assert.True(canCommitPoison);
        Assert.Single(dlqCalls);
        Assert.Equal("invalid_payload:invalid_product_id", dlqCalls[0].Reason);

        var transientHandler = new DelegateKafkaHandler(_ => throw new TimeoutException("MongoDB timeout"));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            processor.ProcessAsync("productsflow.inventory.events.v1", validMessage, transientHandler));
        Assert.Single(dlqCalls); // Transient failure must NOT go to DLQ and must NOT advance offset!
    }

    /// <summary>
    /// Проверяет частичную фиксацию уже подтверждённого префикса пакета Outbox при сбое транспорта и запись метрик.
    /// </summary>
    [Fact]
    public async Task OutboxWorker_Commits_Partial_Prefix_On_MidBatch_Transport_Error_And_Records_Metrics()
    {
        var now = DateTimeOffset.Parse("2026-11-30T10:00:10Z");
        var msg1 = new OutboxMessage(1, "inventory", Guid.NewGuid(), "inventory.adjusted.v1",
            new Dictionary<string, object?> { ["quantity_after"] = 10 }, now.AddSeconds(-2), null, 0, null, null);
        var msg2 = new OutboxMessage(2, "inventory", Guid.NewGuid(), "inventory.adjusted.v1",
            new Dictionary<string, object?> { ["quantity_after"] = 15 }, now.AddSeconds(-1), null, 0, null, null);

        var tx = new FakeOutboxTransaction([msg1, msg2]);
        var factory = new FakeOutboxTransactionFactory(tx);
        var transport = new SequenceOutboxTransport(msg =>
            msg.Id == 1 ? Task.FromResult(true) : Task.FromException<bool>(new IOException("Kafka broker disconnect")));

        using var outboxMetrics = new InventoryOutboxMetrics();
        var publishedRecorded = 0L;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == InventoryOutboxMetrics.MeterName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
        {
            if (instrument.Name == "inventory.outbox.messages")
            {
                foreach (var tag in tags)
                {
                    if (tag.Key == "outcome" && Equals(tag.Value, "published"))
                    {
                        publishedRecorded += measurement;
                    }
                }
            }
        });
        listener.Start();

        var worker = new InventoryOutboxWorkerService(
            factory,
            transport,
            new StaticOptionsMonitor<InventoryOutboxWorkerOptions>(new InventoryOutboxWorkerOptions { BatchSize = 10 }),
            new FixedTimeProvider(now),
            NullLogger<InventoryOutboxWorkerService>.Instance,
            outboxMetrics);

        await Assert.ThrowsAsync<IOException>(() => worker.ProcessBatchAsync());

        // Префикс пакета (msg1) зафиксирован до проброса ошибки!
        Assert.Equal(1, tx.CommitCount);
        Assert.Single(tx.SavedMessages);
        Assert.Equal(1L, tx.SavedMessages[0].Id);
        Assert.NotNull(tx.SavedMessages[0].PublishedAt);
        Assert.Equal(1L, publishedRecorded);
    }

    /// <summary>
    /// Проверяет настройку <c>writeConcern: majority</c> и ограниченной устарелости <c>ReadPreference</c> для MongoDB.
    /// </summary>
    [Fact]
    public void MongoOptions_Configures_Majority_WriteConcern_And_Bounded_Staleness_ReadPreference()
    {
        var defaultOptions = new InventoryMongoOptions
        {
            ConnectionString = "mongodb://localhost:27017"
        };
        var defaultSettings = MongoInventoryReadModelStore.CreateClientSettings(defaultOptions);
        Assert.Equal(WriteConcern.WMajority.With(journal: true), defaultSettings.WriteConcern);
        Assert.Equal(ReadPreference.Primary, defaultSettings.ReadPreference);
        Assert.Equal(10, defaultOptions.FreshnessBudgetSeconds);

        var secondaryOptions = new InventoryMongoOptions
        {
            ConnectionString = "mongodb://localhost:27017",
            WriteConcernMode = "majority",
            ReadPreferenceMode = "SecondaryPreferred",
            MaxStalenessSeconds = 120
        };
        var secondarySettings = MongoInventoryReadModelStore.CreateClientSettings(secondaryOptions);
        Assert.Equal(ReadPreferenceMode.SecondaryPreferred, secondarySettings.ReadPreference.ReadPreferenceMode);
        Assert.Equal(TimeSpan.FromSeconds(120), secondarySettings.ReadPreference.MaxStaleness);
    }

    /// <summary>
    /// Проверяет раздельное построение строк подключения primary и HA read-replica для PostgreSQL Inventory.
    /// </summary>
    [Fact]
    public void PostgresOptions_Builds_Effective_ReadOnly_Replica_ConnectionString_Separately_From_Primary()
    {
        var options = new InventoryPostgresOptions
        {
            ConnectionString = "Host=primary;Port=5432;Database=inventory;Username=app;Password=secret",
            ReadOnlyConnectionString = "Host=standby;Port=5432;Database=inventory;Username=ro;Password=secret",
            MaxPoolSize = 40,
            MinPoolSize = 4,
            CommandTimeoutSeconds = 15
        };

        var primary = options.BuildEffectiveConnectionString();
        var replica = options.BuildEffectiveReadOnlyConnectionString();

        Assert.Contains("Host=primary", primary);
        Assert.NotNull(replica);
        Assert.Contains("Host=standby", replica);
        Assert.Contains("Maximum Pool Size=40", replica);
    }

    /// <summary>
    /// Проверяет детерминированную маршрутизацию SKU по шардам, fencing старого writer и детекцию межшардовых заказов.
    /// </summary>
    [Fact]
    public void ShardRouter_Provides_Deterministic_Sku_Mapping_SingleWriter_Fencing_And_CrossShard_Detection()
    {
        var mapV1 = new InventoryShardMap(
            MapVersion: 1,
            Shards:
            [
                new InventoryShardDescriptor("shard-0", "Host=pg-s0;Database=inv"),
                new InventoryShardDescriptor("shard-1", "Host=pg-s1;Database=inv")
            ]);

        var router = new InventoryShardRouter(mapV1);

        var skuA = Guid.Parse("11111111-1111-1111-1111-111111111101");
        var first = router.ResolveForWrite(skuA);
        var second = router.ResolveForWrite(skuA);
        Assert.Equal(first.Shard.ShardId, second.Shard.ShardId);
        Assert.Equal(1L, first.MapVersion);

        // Найдём SKU на другом шарде для проверки межшардового заказа
        Guid skuOther = Guid.Empty;
        for (var i = 2; i < 200; i++)
        {
            var candidate = Guid.Parse($"11111111-1111-1111-1111-{i:000000000000}");
            if (router.ResolveForWrite(candidate).Shard.ShardId != first.Shard.ShardId)
            {
                skuOther = candidate;
                break;
            }
        }

        Assert.NotEqual(Guid.Empty, skuOther);
        var singlePlan = router.ResolveOrderShards([skuA, skuA]);
        Assert.True(singlePlan.IsSingleShard);
        Assert.False(singlePlan.RequiresCoordinator);

        var crossPlan = router.ResolveOrderShards([skuOther, skuA]);
        Assert.False(crossPlan.IsSingleShard);
        Assert.True(crossPlan.RequiresCoordinator);
        Assert.Equal(2, crossPlan.ProductsByShard.Count);

        // Переключение карты с fenced-шардом (IsWritable=false) блокирует запись старым writer
        var fencedMap = new InventoryShardMap(
            MapVersion: 2,
            Shards:
            [
                new InventoryShardDescriptor("shard-0", "Host=pg-s0;Database=inv", IsWritable: false),
                new InventoryShardDescriptor("shard-1", "Host=pg-s1;Database=inv", IsWritable: true)
            ],
            PinnedProducts: new Dictionary<Guid, string> { [skuA] = "shard-0" });

        router.UpdateMap(fencedMap);
        Assert.Throws<InventoryShardRoutingException>(() => router.ResolveForWrite(skuA));
        Assert.Throws<InventoryShardRoutingException>(() => router.UpdateMap(mapV1)); // rollback version rejected
    }

    /// <summary>
    /// Проверяет наличие обратимых SQL-миграций <c>003</c> с колонками <c>version</c>, индексами retention и настройками autovacuum.
    /// </summary>
    [Fact]
    public void Migration_003_And_Down_Script_Exist_With_Version_Retention_And_Autovacuum_Tuning()
    {
        var migrationsDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "Infrastructure", "ProductsFlow.Inventory.Infrastructure", "Migrations"));

        var upPath = Path.Combine(migrationsDir, "003_highload_versions_and_autovacuum.sql");
        var downPath = Path.Combine(migrationsDir, "003_highload_versions_and_autovacuum_down.sql");

        Assert.True(File.Exists(upPath), $"Missing {upPath}");
        Assert.True(File.Exists(downPath), $"Missing {downPath}");

        var upSql = File.ReadAllText(upPath);
        Assert.Contains("ADD COLUMN IF NOT EXISTS version bigint", upSql);
        Assert.Contains("ix_outbox_messages_published_retention", upSql);
        Assert.Contains("fillfactor = 80", upSql);
        Assert.Contains("autovacuum_vacuum_scale_factor = 0.02", upSql);

        var downSql = File.ReadAllText(downPath);
        Assert.Contains("DROP INDEX IF EXISTS ix_outbox_messages_published_retention", downSql);
        Assert.Contains("RESET (", downSql);
    }

    /// <summary>
    /// Проверяет безопасную запись метрик команд саги и TTL-sweep через <see cref="InventorySagaMetrics"/>.
    /// </summary>
    [Fact]
    public void SagaMetrics_Records_Commands_And_TtlSweep_Without_Errors()
    {
        using var sagaMetrics = new InventorySagaMetrics();
        sagaMetrics.RecordCommand("reserve", "partial", 12.5, 4);
        sagaMetrics.RecordCommand("allocate", "success", 3.2);
        sagaMetrics.RecordTtlSweep(5, 11);
    }

    private sealed class FakeInventoryEventProducer(Action<string, string> onDlq) : IInventoryEventProducer
    {
        public Task PublishEventAsync(KafkaEnvelope envelope, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task PublishDeadLetterAsync(
            string sourceTopic,
            string? key,
            byte[] rawPayload,
            string failureReason,
            CancellationToken cancellationToken = default)
        {
            onDlq(sourceTopic, failureReason);
            return Task.CompletedTask;
        }
    }

    private sealed class DelegateKafkaHandler(Func<KafkaEnvelope, Task> handle) : IInventoryKafkaEventHandler
    {
        public Task HandleAsync(KafkaEnvelope envelope, CancellationToken cancellationToken = default) => handle(envelope);
    }

    private sealed class FakeOutboxTransaction(IReadOnlyList<OutboxMessage> claimed) : IOutboxTransaction
    {
        public List<OutboxMessage> SavedMessages { get; } = [];
        public int CommitCount { get; private set; }

        public Task<IReadOnlyList<OutboxMessage>> ClaimUnpublishedAsync(int limit, DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromResult(claimed);

        public Task SaveAsync(OutboxMessage message, CancellationToken ct = default)
        {
            SavedMessages.Add(message);
            return Task.CompletedTask;
        }

        public Task CommitAsync(CancellationToken ct = default)
        {
            CommitCount++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeOutboxTransactionFactory(IOutboxTransaction tx) : IOutboxTransactionFactory
    {
        public Task<IOutboxTransaction> BeginAsync(CancellationToken ct = default) => Task.FromResult(tx);
    }

    private sealed class SequenceOutboxTransport(Func<OutboxMessage, Task<bool>> handler) : IOutboxTransport
    {
        public Task<bool> PublishAsync(OutboxMessage message, CancellationToken ct = default) => handler(message);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
