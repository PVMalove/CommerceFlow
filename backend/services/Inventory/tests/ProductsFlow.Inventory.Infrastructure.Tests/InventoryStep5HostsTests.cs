using Confluent.Kafka;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Inventory.Application;
using ProductsFlow.Inventory.Application.Abstractions;
using ProductsFlow.Inventory.Application.Reservations.Expire;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.Repositories;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Inventory.Host.Migrator;
using ProductsFlow.Inventory.Host.OutboxWorker;
using ProductsFlow.Inventory.Host.ReadModelWorker;
using ProductsFlow.Inventory.Host.SagaWorker;
using ProductsFlow.Inventory.Messaging.Kafka;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.Kafka.Serialization;
using InventoryAggregate = ProductsFlow.Inventory.Domain.Aggregates.Inventory;

namespace ProductsFlow.Inventory.Infrastructure.Tests;

/// <summary>
/// Тесты Шага 5 (4 не-веб хоста Inventory без Docker):
/// <see cref="InventoryMigratorCommand"/>, <see cref="InventoryOutboxWorkerService"/> (backoff),
/// <see cref="InventoryReadModelWorkerService"/> (Kafka consumer → MongoDB projections + ручной offset + DLQ)
/// и <see cref="InventoryReservationTtlSweepWorker"/> (фоновое TTL-освобождение).
/// </summary>
public sealed class InventoryStep5HostsTests
{
    private static readonly DateTimeOffset FixedUtcNow = DateTimeOffset.Parse("2026-03-15T12:00:00Z");

    /// <summary>
    /// Проверяет разбор флагов <c>--migrate</c> и <c>--bootstrap-readmodel</c> и отказ на неизвестный аргумент.
    /// </summary>
    [Fact]
    public void MigratorCommandLineParsesFlagsAndRejectsInvalidArguments()
    {
        var migrateOnly = InventoryMigratorCommand.Parse(["--migrate"]);
        Assert.True(migrateOnly.RunPostgresMigrations);
        Assert.False(migrateOnly.BootstrapMongoReadModel);

        var both = InventoryMigratorCommand.Parse(["--migrate", "--bootstrap-readmodel"]);
        Assert.True(both.RunPostgresMigrations);
        Assert.True(both.BootstrapMongoReadModel);

        Assert.Throws<ArgumentException>(() => InventoryMigratorCommand.Parse([]));
        Assert.Throws<ArgumentException>(() => InventoryMigratorCommand.Parse(["--unknown"]));
    }

    /// <summary>
    /// Проверяет <see cref="InventoryOutboxWorkerService.ProcessBatchAsync"/>:
    /// успешная публикация помечает <c>PublishedAt</c>, а ошибка брокера переносит <c>NextAttemptAt</c> с backoff.
    /// </summary>
    /// <returns>Задача проверки outbox-воркера.</returns>
    [Fact]
    public async Task OutboxWorkerPublishesBatchAndAppliesExponentialBackoffOnFailureAsync()
    {
        var msgOk = new OutboxMessage(1, "Inventory", Guid.NewGuid(), "inventory.adjusted.v1",
            new Dictionary<string, object?> { ["delta"] = 5 }, FixedUtcNow, null, 0, null, null);
        var msgFail = new OutboxMessage(2, "Inventory", Guid.NewGuid(), "inventory.adjusted.v1",
            new Dictionary<string, object?> { ["delta"] = 3 }, FixedUtcNow, null, 1, null, null);

        var fakeTx = new FakeOutboxTransaction([msgOk, msgFail]);
        var transport = new SelectiveOutboxTransport(id => id == 1);
        var worker = new InventoryOutboxWorkerService(
            new FakeOutboxFactory(fakeTx),
            transport,
            new StaticOptionsMonitor<InventoryOutboxWorkerOptions>(new InventoryOutboxWorkerOptions { BatchSize = 10 }),
            new FixedTimeProvider(FixedUtcNow),
            NullLogger<InventoryOutboxWorkerService>.Instance);

        var published = await worker.ProcessBatchAsync();

        Assert.Equal(1, published);
        Assert.True(fakeTx.Committed);
        Assert.Equal(2, fakeTx.Saved.Count);
        Assert.NotNull(fakeTx.Saved[0].PublishedAt);
        Assert.Null(fakeTx.Saved[1].PublishedAt);
        Assert.Equal(2, fakeTx.Saved[1].Attempts);
        Assert.Equal(FixedUtcNow.AddSeconds(4), fakeTx.Saved[1].NextAttemptAt);
    }

    /// <summary>
    /// Проверяет, что <see cref="InventoryOutboxWorkerService"/> использует <see cref="ILeasedOutbox"/>
    /// (короткий claim + пакетный complete без удержания транзакции БД на сетевом I/O).
    /// </summary>
    /// <returns>Задача проверки leased outbox Inventory.</returns>
    [Fact]
    public async Task OutboxWorkerUsesLeasedBatchWithoutHoldingDbTransactionAsync()
    {
        var msgOk = new OutboxMessage(1, "Inventory", Guid.NewGuid(), "inventory.adjusted.v1",
            new Dictionary<string, object?> { ["delta"] = 5 }, FixedUtcNow, null, 0, null, null);
        var msgFail = new OutboxMessage(2, "Inventory", Guid.NewGuid(), "inventory.adjusted.v1",
            new Dictionary<string, object?> { ["delta"] = 3 }, FixedUtcNow, null, 1, null, null);

        var leased = new FakeLeasedOutboxFactory([msgOk, msgFail]);
        var worker = new InventoryOutboxWorkerService(
            leased,
            new SelectiveOutboxTransport(id => id == 1),
            new StaticOptionsMonitor<InventoryOutboxWorkerOptions>(new InventoryOutboxWorkerOptions { BatchSize = 10 }),
            new FixedTimeProvider(FixedUtcNow),
            NullLogger<InventoryOutboxWorkerService>.Instance);

        var published = await worker.ProcessBatchAsync();

        Assert.Equal(1, published);
        Assert.Equal(0, leased.BeginCalls);
        Assert.Equal(1, leased.ClaimCalls);
        Assert.Equal(1, leased.CompleteCalls);
        Assert.Equal(2, leased.Completed.Count);
        Assert.Equal(FixedUtcNow, leased.Completed[0].PublishedAt);
        Assert.Equal(2, leased.Completed[1].Attempts);
    }

    /// <summary>
    /// Проверяет <see cref="InventoryReadModelWorkerService.ConsumeOneAsync"/>:
    /// валидные события <c>inventory.adjusted.v1</c> и <c>inventory.reserved.v1</c> обновляют проектор и фиксируют offset,
    /// а poison-pill уходит в DLQ с фиксацией offset.
    /// </summary>
    /// <returns>Задача проверки Kafka → MongoDB ReadModelWorker.</returns>
    [Fact]
    public async Task ReadModelWorkerProjectsValidEventsCommitsOffsetAndIsolatesPoisonPillAsync()
    {
        var projector = new RecordingProjector();
        var services = new ServiceCollection();
        services.AddSingleton<IInventoryReadModelProjector>(projector);
        services.AddInventoryReadModelProjections();
        using var provider = services.BuildServiceProvider();

        var producer = new RecordingEventProducer();
        using var metrics = new InventoryKafkaMetrics();
        var processor = new InventoryKafkaEventProcessor(producer, metrics);
        var eventHandler = new InventoryReadModelKafkaEventHandler(provider.GetRequiredService<IServiceScopeFactory>());
        var worker = new InventoryReadModelWorkerService(
            processor,
            eventHandler,
            new StaticOptionsMonitor<InventoryKafkaOptions>(new InventoryKafkaOptions { BootstrapServers = "kafka:9092" }),
            new StaticOptionsMonitor<InventoryReadModelWorkerOptions>(new InventoryReadModelWorkerOptions()),
            NullLogger<InventoryReadModelWorkerService>.Instance);

        var productId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        var adjustedMsg = KafkaMessageCodec.Encode(new KafkaEnvelope(
            Guid.NewGuid(),
            "inventory.adjusted.v1",
            productId.ToString("D"),
            $"{{\"product_id\":\"{productId:D}\",\"delta\":10,\"quantity_after\":10}}",
            FixedUtcNow));

        var reservedMsg = KafkaMessageCodec.Encode(new KafkaEnvelope(
            Guid.NewGuid(),
            "inventory.reserved.v1",
            orderId.ToString("D"),
            $"{{\"order_id\":\"{orderId:D}\",\"expires_at\":\"{FixedUtcNow.AddMinutes(15):O}\",\"confirmed_lines\":[{{\"product_id\":\"{productId:D}\",\"quantity\":2}}],\"unavailable_lines\":[]}}",
            FixedUtcNow));

        var poisonMsg = new Message<string, byte[]> { Key = "corrupt", Value = "bad"u8.ToArray() };

        var fakeConsumer = new FakeKafkaConsumer([adjustedMsg, reservedMsg, poisonMsg]);

        Assert.True(await worker.ConsumeOneAsync(fakeConsumer, InventoryKafkaTopics.InventoryEvents, CancellationToken.None));
        Assert.True(await worker.ConsumeOneAsync(fakeConsumer, InventoryKafkaTopics.InventoryEvents, CancellationToken.None));
        Assert.True(await worker.ConsumeOneAsync(fakeConsumer, InventoryKafkaTopics.InventoryEvents, CancellationToken.None));
        Assert.False(await worker.ConsumeOneAsync(fakeConsumer, InventoryKafkaTopics.InventoryEvents, CancellationToken.None));

        Assert.Equal(3, fakeConsumer.StoredOffsets);
        Assert.Equal(3, fakeConsumer.CommittedOffsets);

        var stockView = Assert.Single(projector.Stocks);
        Assert.Equal(productId, stockView.ProductId);
        Assert.Equal(10, stockView.Quantity);

        var resView = Assert.Single(projector.Reservations);
        Assert.Equal(orderId, resView.OrderId);
        Assert.Equal("active", resView.Status);
        Assert.Single(resView.Lines);

        Assert.Single(producer.DeadLetters);
    }

    /// <summary>
    /// Проверяет, что два события <c>inventory.adjusted.v1</c> в пределах одной миллисекунды
    /// получают строго монотонные <c>ProjectionVersion</c> из <c>outbox_id</c> (без коллизии),
    /// а <c>reserved_after</c> сохраняется и не обнуляет активные резервы в проекции MongoDB.
    /// </summary>
    /// <returns>Задача проверки монотонного watermark и сохранения резерва.</returns>
    [Fact]
    public async Task ReadModelWorkerPreservesReservedAfterAndUsesMonotonicOutboxIdWithinSameMillisecondAsync()
    {
        var productId = Guid.NewGuid();
        var aggregate = InventoryAggregate.Reconstitute(new(productId, 10, 3));
        Assert.True(aggregate.Adjust(5, FixedUtcNow).IsSuccess);
        Assert.True(aggregate.Adjust(2, FixedUtcNow).IsSuccess);

        var domainEvents = aggregate.PullEvents();
        Assert.Equal(2, domainEvents.Count);
        Assert.Equal(3, domainEvents[0].ReservedAfter);
        Assert.Equal(3, domainEvents[0].ToPayload()["reserved_after"]);
        Assert.Equal(3, domainEvents[1].ReservedAfter);

        var capturingProducer = new CapturingEventProducer();
        var outboxTransport = new InventoryKafkaOutboxTransport(capturingProducer);
        Assert.True(await outboxTransport.PublishAsync(
            new OutboxMessage(101, "Inventory", productId, domainEvents[0].EventType, domainEvents[0].ToPayload(), FixedUtcNow, null, 0, null, null),
            CancellationToken.None));
        Assert.True(await outboxTransport.PublishAsync(
            new OutboxMessage(102, "Inventory", productId, domainEvents[1].EventType, domainEvents[1].ToPayload(), FixedUtcNow, null, 0, null, null),
            CancellationToken.None));

        Assert.Equal(2, capturingProducer.Envelopes.Count);
        var encodedMessages = capturingProducer.Envelopes.Select(e => KafkaMessageCodec.Encode(e)).ToArray();

        var projector = new RecordingProjector();
        var services = new ServiceCollection();
        services.AddSingleton<IInventoryReadModelProjector>(projector);
        services.AddInventoryReadModelProjections();
        using var provider = services.BuildServiceProvider();

        using var metrics = new InventoryKafkaMetrics();
        var processor = new InventoryKafkaEventProcessor(capturingProducer, metrics);
        var eventHandler = new InventoryReadModelKafkaEventHandler(provider.GetRequiredService<IServiceScopeFactory>());
        var worker = new InventoryReadModelWorkerService(
            processor,
            eventHandler,
            new StaticOptionsMonitor<InventoryKafkaOptions>(new InventoryKafkaOptions { BootstrapServers = "kafka:9092" }),
            new StaticOptionsMonitor<InventoryReadModelWorkerOptions>(new InventoryReadModelWorkerOptions()),
            NullLogger<InventoryReadModelWorkerService>.Instance);

        var fakeConsumer = new FakeKafkaConsumer(encodedMessages);
        Assert.True(await worker.ConsumeOneAsync(fakeConsumer, InventoryKafkaTopics.InventoryEvents, CancellationToken.None));
        Assert.True(await worker.ConsumeOneAsync(fakeConsumer, InventoryKafkaTopics.InventoryEvents, CancellationToken.None));

        Assert.Equal(2, projector.Stocks.Count);
        Assert.Equal(101, projector.Stocks[0].ProjectionVersion);
        Assert.Equal(15, projector.Stocks[0].Quantity);
        Assert.Equal(3, projector.Stocks[0].Reserved);
        Assert.Equal(12, projector.Stocks[0].Available);

        Assert.Equal(102, projector.Stocks[1].ProjectionVersion);
        Assert.Equal(17, projector.Stocks[1].Quantity);
        Assert.Equal(3, projector.Stocks[1].Reserved);
        Assert.Equal(14, projector.Stocks[1].Available);
    }

    /// <summary>
    /// Проверяет <see cref="InventoryReservationTtlSweepWorker.RunOnceAsync"/> через полный CQRS-конвейер.
    /// </summary>
    /// <returns>Задача проверки TTL-sweep воркера.</returns>
    [Fact]
    public async Task SagaWorkerTtlSweepExpiresStaleReservationsViaCqrsHandlerAsync()
    {
        var productId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var harness = new TtlSweepHarness(productId, orderId, FixedUtcNow);

        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FixedTimeProvider(FixedUtcNow));
        services.AddSingleton<IInventoryUnitOfWorkFactory>(harness);
        services.AddInventoryUseCases();
        using var provider = services.BuildServiceProvider();

        var worker = new InventoryReservationTtlSweepWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new StaticOptionsMonitor<InventorySagaWorkerOptions>(new InventorySagaWorkerOptions { TtlSweepBatchLimit = 20 }),
            new FixedTimeProvider(FixedUtcNow),
            NullLogger<InventoryReservationTtlSweepWorker>.Instance);

        var result = await worker.RunOnceAsync();

        Assert.Equal(1, result.ExpiredCount);
        Assert.Equal(1, result.ReleasedLinesCount);
        Assert.Equal(0, harness.Stock.Reserved);
        Assert.Equal(ReservationStatus.Expired, harness.Reservation.Status);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class FakeOutboxFactory(IOutboxTransaction tx) : IOutboxTransactionFactory
    {
        public Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken = default) => Task.FromResult(tx);
    }

    private sealed class FakeOutboxTransaction(IReadOnlyList<OutboxMessage> pending) : IOutboxTransaction
    {
        public List<OutboxMessage> Saved { get; } = [];
        public bool Committed { get; private set; }
        public Task<IReadOnlyList<OutboxMessage>> ClaimUnpublishedAsync(int batchSize, DateTimeOffset now, CancellationToken cancellationToken = default) => Task.FromResult(pending);
        public Task SaveAsync(OutboxMessage message, CancellationToken cancellationToken = default) { Saved.Add(message); return Task.CompletedTask; }
        public Task CommitAsync(CancellationToken cancellationToken = default) { Committed = true; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SelectiveOutboxTransport(Func<long, bool> shouldSucceed) : IOutboxTransport
    {
        public Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken) =>
            Task.FromResult(shouldSucceed(message.Id));
    }

    private sealed class RecordingProjector : IInventoryReadModelProjector
    {
        public List<InventoryStockReadView> Stocks { get; } = [];
        public List<InventoryReservationReadView> Reservations { get; } = [];
        public Task UpsertStockAsync(InventoryStockReadView view, CancellationToken cancellationToken = default) { Stocks.Add(view); return Task.CompletedTask; }
        public Task UpsertReservationAsync(InventoryReservationReadView view, CancellationToken cancellationToken = default) { Reservations.Add(view); return Task.CompletedTask; }
    }

    private sealed class RecordingEventProducer : IInventoryEventProducer
    {
        public List<string> DeadLetters { get; } = [];
        public Task PublishEventAsync(KafkaEnvelope envelope, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task PublishDeadLetterAsync(string sourceTopic, string? partitionKey, byte[] rawPayload, string reason, CancellationToken cancellationToken = default)
        {
            DeadLetters.Add($"{sourceTopic}:{reason}");
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingEventProducer : IInventoryEventProducer
    {
        public List<KafkaEnvelope> Envelopes { get; } = [];
        public Task PublishEventAsync(KafkaEnvelope envelope, CancellationToken cancellationToken = default)
        {
            Envelopes.Add(envelope);
            return Task.CompletedTask;
        }

        public Task PublishDeadLetterAsync(string sourceTopic, string? partitionKey, byte[] rawPayload, string reason, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeKafkaConsumer(IEnumerable<Message<string, byte[]>> messages) : IConsumer<string, byte[]>
    {
        private readonly Queue<Message<string, byte[]>> queue = new(messages);
        private long nextOffset;
        public int StoredOffsets { get; private set; }
        public int CommittedOffsets { get; private set; }

        public ConsumeResult<string, byte[]>? Consume(TimeSpan timeout)
        {
            if (queue.Count == 0) return null;
            return new ConsumeResult<string, byte[]>
            {
                Topic = InventoryKafkaTopics.InventoryEvents,
                Partition = new Partition(0),
                Offset = new Offset(nextOffset++),
                Message = queue.Dequeue()
            };
        }

        public void StoreOffset(ConsumeResult<string, byte[]> result) => StoredOffsets++;
        public void Commit(ConsumeResult<string, byte[]> result) => CommittedOffsets++;

        public string MemberId => "fake";
        public List<TopicPartition> Assignment => [];
        public List<string> Subscription => [];
        public IConsumerGroupMetadata ConsumerGroupMetadata => throw new NotSupportedException();
        public Handle Handle => throw new NotSupportedException();
        public string Name => "fake-consumer";
        public ConsumeResult<string, byte[]> Consume(int millisecondsTimeout) => Consume(TimeSpan.FromMilliseconds(millisecondsTimeout))!;
        public ConsumeResult<string, byte[]> Consume(CancellationToken cancellationToken = default) => Consume(TimeSpan.Zero)!;
        public void Subscribe(IEnumerable<string> topics) { }
        public void Subscribe(string topic) { }
        public void Unsubscribe() { }
        public void Assign(TopicPartition partition) { }
        public void Assign(TopicPartitionOffset partition) { }
        public void Assign(IEnumerable<TopicPartitionOffset> partitions) { }
        public void Assign(IEnumerable<TopicPartition> partitions) { }
        public void IncrementalAssign(IEnumerable<TopicPartitionOffset> partitions) { }
        public void IncrementalAssign(IEnumerable<TopicPartition> partitions) { }
        public void IncrementalUnassign(IEnumerable<TopicPartition> partitions) { }
        public void Unassign() { }
        public void StoreOffset(TopicPartitionOffset offset) => StoredOffsets++;
        public List<TopicPartitionOffset> Commit() => [];
        public void Commit(IEnumerable<TopicPartitionOffset> offsets) => CommittedOffsets++;
        public void Seek(TopicPartitionOffset tpo) { }
        public void Pause(IEnumerable<TopicPartition> partitions) { }
        public void Resume(IEnumerable<TopicPartition> partitions) { }
        public List<TopicPartitionOffset> Committed(TimeSpan timeout) => [];
        public List<TopicPartitionOffset> Committed(IEnumerable<TopicPartition> partitions, TimeSpan timeout) => [];
        public Offset Position(TopicPartition partition) => Offset.Unset;
        public List<TopicPartitionOffset> OffsetsForTimes(IEnumerable<TopicPartitionTimestamp> timestampsToSearch, TimeSpan timeout) => [];
        public WatermarkOffsets GetWatermarkOffsets(TopicPartition topicPartition) => new(Offset.Unset, Offset.Unset);
        public WatermarkOffsets QueryWatermarkOffsets(TopicPartition topicPartition, TimeSpan timeout) => new(Offset.Unset, Offset.Unset);
        public void Close() { }
        public int AddBrokers(string brokers) => 0;
        public void SetSaslCredentials(string username, string password) { }
        public void Dispose() { }
    }

    private sealed class TtlSweepHarness : IInventoryUnitOfWorkFactory
    {
        public InventoryAggregate Stock { get; }
        public Reservation Reservation { get; private set; }

        public TtlSweepHarness(Guid productId, Guid orderId, DateTimeOffset now)
        {
            Stock = InventoryAggregate.Reconstitute(new(productId, 10, 3));
            Reservation = Reservation.Create(
                orderId,
                [ReservationLine.Create(Guid.NewGuid(), productId, 3, ReservationLineStatus.Confirmed).Value],
                15,
                now.AddMinutes(-20));
        }

        public Task<IInventoryUnitOfWork> BeginAsync(CancellationToken cancellationToken = default, string? actorId = null, string? traceContext = null) =>
            Task.FromResult<IInventoryUnitOfWork>(new Unit(this));

        private sealed class Unit(TtlSweepHarness owner) : IInventoryUnitOfWork
        {
            public IInventoryRepository Inventory { get; } = new StockRepo(owner);
            public IReservationRepository Reservations { get; } = new ResRepo(owner);
            public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class StockRepo(TtlSweepHarness owner) : IInventoryRepository
        {
            public Task<InventoryAggregate?> GetByProductIdAsync(Guid productId, CancellationToken cancellationToken = default) =>
                Task.FromResult<InventoryAggregate?>(owner.Stock);
            public Task<bool> CreateZeroAsync(Guid productId, CancellationToken cancellationToken = default) => Task.FromResult(false);
            public Task<Result<InventoryAggregate, DomainError>?> AdjustAsync(Guid productId, int delta, string reason, CancellationToken cancellationToken = default) =>
                Task.FromResult<Result<InventoryAggregate, DomainError>?>(null);
            public Task<Result<InventoryAggregate, DomainError>?> ReserveAsync(Guid productId, int quantity, CancellationToken cancellationToken = default) =>
                Task.FromResult<Result<InventoryAggregate, DomainError>?>(null);
            public Task<Result<InventoryAggregate, DomainError>?> ReleaseAsync(Guid productId, int quantity, CancellationToken cancellationToken = default)
            {
                var r = owner.Stock.Release(quantity);
                return Task.FromResult<Result<InventoryAggregate, DomainError>?>(
                    r.IsSuccess ? Result.Success<InventoryAggregate, DomainError>(owner.Stock) : Result.Failure<InventoryAggregate, DomainError>(r.Error));
            }
        }

        private sealed class ResRepo(TtlSweepHarness owner) : IReservationRepository
        {
            public Task<Reservation?> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) => Task.FromResult<Reservation?>(owner.Reservation);
            public Task<bool> TryCreateAsync(Reservation reservation, CancellationToken cancellationToken = default) => Task.FromResult(false);
            public Task<IReadOnlyList<Reservation>> ClaimExpiredAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyList<Reservation>>([owner.Reservation]);
            public Task SaveAsync(Reservation reservation, CancellationToken cancellationToken = default) { owner.Reservation = reservation; return Task.CompletedTask; }
        }
    }

    private sealed class FakeLeasedOutboxFactory(IReadOnlyList<OutboxMessage> pending) : IOutboxTransactionFactory, ILeasedOutbox
    {
        public int BeginCalls { get; private set; }
        public int ClaimCalls { get; private set; }
        public int CompleteCalls { get; private set; }
        public List<OutboxMessage> Completed { get; } = [];
        public Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken) { BeginCalls++; throw new InvalidOperationException(); }
        public Task<IReadOnlyList<OutboxMessage>> ClaimAsync(int limit, DateTimeOffset now, Guid leaseId, DateTimeOffset leaseUntil, CancellationToken cancellationToken) { ClaimCalls++; return Task.FromResult(pending); }
        public Task CompleteAsync(Guid leaseId, IReadOnlyList<OutboxMessage> messages, CancellationToken cancellationToken) { CompleteCalls++; Completed.AddRange(messages); return Task.CompletedTask; }
    }
}
