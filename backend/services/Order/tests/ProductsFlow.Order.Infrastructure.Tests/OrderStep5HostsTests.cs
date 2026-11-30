using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Order.Application;
using ProductsFlow.Order.Domain.Aggregates;
using ProductsFlow.Order.Domain.DomainEvents;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;
using ProductsFlow.Order.Host.Migrator;
using ProductsFlow.Order.Host.OutboxWorker;
using ProductsFlow.Order.Host.SagaWorker;
using ProductsFlow.Order.Messaging.Kafka;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Infrastructure.Tests;

/// <summary>
/// Модульные проверки Шага 5 (все не-веб хосты и воркеры Order без Docker):
/// <see cref="OrderMigratorCommandLine"/>, <see cref="OrderOutboxWorker"/> (backoff и коммит outbox),
/// <see cref="OrderSagaKafkaReplyHandler"/> (маршрутизация 5 ответов саги в CQRS + DLQ) и
/// <see cref="OrderKafkaSagaReplyWorker"/> (ручной <c>StoreOffset</c>/<c>Commit</c> строго после обработки).
/// </summary>
public sealed class OrderStep5HostsTests
{
    private static readonly DateTimeOffset FixedUtcNow = DateTimeOffset.Parse("2026-03-15T12:00:00Z");

    /// <summary>
    /// Проверяет разбор аргументов командной строки хоста миграций <c>Host.Migrator</c>.
    /// </summary>
    [Fact]
    public void MigratorCommandLineAcceptsMigrateAndRejectsInvalidFlags()
    {
        var (command, hostArgs) = OrderMigratorCommandLine.Parse(["--migrate", "--environment=Production"]);
        Assert.Equal("--migrate", command);
        Assert.Equal(["--environment=Production"], hostArgs);

        Assert.Throws<ArgumentException>(() => OrderMigratorCommandLine.Parse([]));
        Assert.Throws<ArgumentException>(() => OrderMigratorCommandLine.Parse(["--migrate", "--migrate"]));
        Assert.Throws<ArgumentException>(() => OrderMigratorCommandLine.Parse(["--migrate", "--drop-all"]));
    }

    /// <summary>
    /// Проверяет <see cref="OrderOutboxWorker.ProcessBatchAsync"/>: при успехе выставляется <c>PublishedAt</c>,
    /// при временном сбое брокера Kafka увеличивается <c>Attempts</c> и рассчитывается экспоненциальный <c>NextAttemptAt</c>.
    /// </summary>
    /// <returns>Задача проверки воркера outbox.</returns>
    [Fact]
    public async Task OutboxWorkerCommitsPublishedMessagesAndAppliesExponentialBackoffOnFailureAsync()
    {
        var clock = new FixedTimeProvider(FixedUtcNow);
        var message1 = new OutboxMessage(
            1, "Order", Guid.NewGuid(), "order.completed.v1",
            new Dictionary<string, object?> { ["total"] = 100 }, FixedUtcNow);
        var message2 = new OutboxMessage(
            2, "Order", Guid.NewGuid(), "order.completed.v1",
            new Dictionary<string, object?> { ["total"] = 200 }, FixedUtcNow, Attempts: 1);

        var outboxFactory = new FakeOutboxTransactionFactory([message1, message2]);
        var transport = new SequenceOutboxTransport([true, false]);
        var worker = new OrderOutboxWorker(
            outboxFactory,
            transport,
            new StaticOptionsMonitor<OrderOutboxWorkerOptions>(new OrderOutboxWorkerOptions { BatchSize = 10 }),
            clock,
            NullLogger<OrderOutboxWorker>.Instance);

        var published = await worker.ProcessBatchAsync(CancellationToken.None);

        Assert.Equal(1, published);
        Assert.True(outboxFactory.LastTransaction!.Committed);
        var saved = outboxFactory.LastTransaction.SavedMessages;
        Assert.Equal(2, saved.Count);
        Assert.Equal(FixedUtcNow, saved[0].PublishedAt);
        Assert.Null(saved[1].PublishedAt);
        Assert.Equal(2, saved[1].Attempts);
        Assert.Equal(FixedUtcNow.AddSeconds(4), saved[1].NextAttemptAt);
    }

    /// <summary>
    /// Проверяет leased-путь <see cref="OrderOutboxWorker.ProcessBatchAsync"/>:
    /// захват и пакетная фиксация через <see cref="ILeasedOutbox"/> без удержания транзакции БД и с partial flush при сбое.
    /// </summary>
    /// <returns>Задача проверки leased outbox.</returns>
    [Fact]
    public async Task OutboxWorkerUsesLeasedBatchAndFlushesCompletedPrefixOnMidBatchErrorAsync()
    {
        var clock = new FixedTimeProvider(FixedUtcNow);
        var m1 = new OutboxMessage(10, "Order", Guid.NewGuid(), "order.completed.v1", new Dictionary<string, object?>(), FixedUtcNow);
        var m2 = new OutboxMessage(11, "Order", Guid.NewGuid(), "order.completed.v1", new Dictionary<string, object?>(), FixedUtcNow);

        var leased = new RecordingLeasedOutboxFactory([m1, m2]);
        var worker = new OrderOutboxWorker(
            leased,
            new ThrowingOnSecondTransport(),
            new StaticOptionsMonitor<OrderOutboxWorkerOptions>(new OrderOutboxWorkerOptions { BatchSize = 10 }),
            clock,
            NullLogger<OrderOutboxWorker>.Instance);

        await Assert.ThrowsAsync<IOException>(() => worker.ProcessBatchAsync(CancellationToken.None));

        Assert.Equal(0, leased.BeginCalls);
        Assert.Equal(1, leased.ClaimCalls);
        Assert.Equal(1, leased.CompleteCalls);
        var flushed = Assert.Single(leased.CompletedMessages);
        Assert.Equal(10, flushed.Id);
        Assert.Equal(FixedUtcNow, flushed.PublishedAt);
    }

    /// <summary>
    /// Проверяет сквозную обработку 4 ответов саги из Kafka (<c>inventory.reserved.v1</c> → <c>payment.authorized.v1</c>
    /// → <c>inventory.allocated.v1</c> → <c>payment.captured.v1</c>) через <see cref="OrderKafkaSagaReplyWorker"/>,
    /// ручной <c>StoreOffset</c>/<c>Commit</c>, генерацию Kafka-ready <see cref="OrderCompleted"/> и изоляцию битого JSON в DLQ.
    /// </summary>
    /// <returns>Задача проверки Kafka-консьюмера ответов саги.</returns>
    [Fact]
    public async Task KafkaSagaReplyWorkerProcessesFullSagaCommitsOffsetsManuallyAndRoutesBadJsonToDlqAsync()
    {
        var store = new InMemorySagaStore();
        var userId = Guid.NewGuid();
        var productId = ProductId.Create(Guid.NewGuid()).Value;
        var order = OrderAggregate.Create(
            OrderId.NewId(),
            CustomerId.Create(userId).Value,
            [OrderLine.CreateFromKopecks(Guid.NewGuid(), productId.Value, 2, 1500).Value],
            FixedUtcNow).Value;
        store.Orders[order.Id.Value] = order;

        var fakeProducer = new RecordingOrderEventProducer();
        using var metrics = new OrderKafkaMetrics();

        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FixedTimeProvider(FixedUtcNow));
        services.AddSingleton<ICheckoutUnitOfWorkFactory>(store);
        services.AddSingleton<IOrderEventProducer>(fakeProducer);
        services.AddSingleton(metrics);
        services.AddSingleton<OrderKafkaReplyProcessor>();
        services.AddOrderSagaCoordinationUseCases();
        services.AddSingleton<OrderSagaKafkaReplyHandler>();

        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var worker = new OrderKafkaSagaReplyWorker(
            provider.GetRequiredService<OrderKafkaReplyProcessor>(),
            provider.GetRequiredService<OrderSagaKafkaReplyHandler>(),
            new StaticOptionsMonitor<OrderKafkaOptions>(new OrderKafkaOptions { BootstrapServers = "kafka:9092" }),
            new StaticOptionsMonitor<OrderSagaWorkerOptions>(new OrderSagaWorkerOptions
                { KafkaConsumeTimeoutMilliseconds = 50 }),
            NullLogger<OrderKafkaSagaReplyWorker>.Instance);

        var authId = Guid.NewGuid();
        var messages = new Queue<ConsumeResult<string, byte[]>>([
            WrapConsume(OrderKafkaTopics.SagaReplies, 0, 0, "inventory.reserved.v1", order.Id.Value,
                JsonSerializer.Serialize(new { confirmed_product_ids = new[] { productId.Value } })),
            WrapConsume(OrderKafkaTopics.SagaReplies, 0, 1, "payment.authorized.v1", order.Id.Value,
                JsonSerializer.Serialize(new { outcome = "authorized", payment_authorization_id = authId })),
            WrapConsume(OrderKafkaTopics.SagaReplies, 0, 2, "inventory.allocated.v1", order.Id.Value, "{}"),
            WrapConsume(OrderKafkaTopics.SagaReplies, 0, 3, "payment.captured.v1", order.Id.Value,
                JsonSerializer.Serialize(new { payment_authorization_id = authId })),
            WrapConsume(OrderKafkaTopics.SagaReplies, 0, 4, "inventory.reserved.v1", order.Id.Value, "{broken-json")
        ]);

        var fakeConsumer = new FakeKafkaConsumer(messages);

        for (var step = 0; step < 5; step++)
        {
            Assert.True(
                await worker.ConsumeOneAsync(fakeConsumer, OrderKafkaTopics.SagaReplies, CancellationToken.None));
        }

        Assert.False(await worker.ConsumeOneAsync(fakeConsumer, OrderKafkaTopics.SagaReplies, CancellationToken.None));
        Assert.Equal(5, fakeConsumer.StoredOffsets.Count);
        Assert.Equal(5, fakeConsumer.CommittedOffsets.Count);

        Assert.Equal(OrderStatus.Completed, store.Orders[order.Id.Value].Status);
        Assert.Equal(SagaStep.Captured, store.Orders[order.Id.Value].Step);
        var completed = Assert.IsType<OrderCompleted>(Assert.Single(store.PublishedEvents));
        Assert.Equal(order.Id.Value.ToString("D"), completed.PartitionKey);

        var dlq = Assert.Single(fakeProducer.DeadLetters);
        Assert.Equal("invalid_json_payload", dlq.Reason);
    }

    private static ConsumeResult<string, byte[]> WrapConsume(
        string topic, int partition, long offset, string eventType, Guid orderId, string payloadJson)
    {
        var message = OrderKafkaMessageCodec.Encode(
            new OrderKafkaEnvelope(Guid.NewGuid(), eventType, orderId, payloadJson, FixedUtcNow));
        return new ConsumeResult<string, byte[]>
        {
            Topic = topic,
            Partition = new Partition(partition),
            Offset = new Offset(offset),
            Message = message
        };
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class SequenceOutboxTransport(bool[] outcomes) : IOutboxTransport
    {
        private int index;

        public Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken) =>
            Task.FromResult(outcomes[index++]);
    }

    private sealed class FakeOutboxTransactionFactory(IReadOnlyList<OutboxMessage> pending) : IOutboxTransactionFactory
    {
        public FakeOutboxTransaction? LastTransaction
        {
            get;
            private set;
        }

        public Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken)
        {
            LastTransaction = new FakeOutboxTransaction(pending);
            return Task.FromResult<IOutboxTransaction>(LastTransaction);
        }
    }

    private sealed class FakeOutboxTransaction(IReadOnlyList<OutboxMessage> pending) : IOutboxTransaction
    {
        public List<OutboxMessage> SavedMessages
        {
            get;
        } = [];

        public bool Committed
        {
            get;
            private set;
        }

        public Task<IReadOnlyList<OutboxMessage>> ClaimUnpublishedAsync(int batchSize, DateTimeOffset now,
            CancellationToken cancellationToken) =>
            Task.FromResult(pending);

        public Task SaveAsync(OutboxMessage message, CancellationToken cancellationToken)
        {
            SavedMessages.Add(message);
            return Task.CompletedTask;
        }

        public Task CommitAsync(CancellationToken cancellationToken)
        {
            Committed = true;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingOrderEventProducer : IOrderEventProducer
    {
        public List<(string SourceTopic, string Reason)> DeadLetters
        {
            get;
        } = [];

        public Task PublishAsync(OrderKafkaEnvelope envelope, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task PublishDeadLetterAsync(
            string sourceTopic,
            string? partitionKey,
            byte[] rawPayload,
            string reason,
            CancellationToken cancellationToken = default)
        {
            DeadLetters.Add((sourceTopic, reason));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeKafkaConsumer(Queue<ConsumeResult<string, byte[]>> queue) : IConsumer<string, byte[]>
    {
        public List<long> StoredOffsets
        {
            get;
        } = [];

        public List<long> CommittedOffsets
        {
            get;
        } = [];

        public string MemberId => "member-1";
        public List<TopicPartition> Assignment => [];
        public List<string> Subscription => [];
        public IConsumerGroupMetadata ConsumerGroupMetadata => throw new NotSupportedException();
        public Handle Handle => throw new NotSupportedException();
        public string Name => "fake-consumer";

        public ConsumeResult<string, byte[]> Consume(int millisecondsTimeout) =>
            queue.Count > 0 ? queue.Dequeue() : null!;

        public ConsumeResult<string, byte[]> Consume(CancellationToken cancellationToken = default) =>
            queue.Count > 0 ? queue.Dequeue() : null!;

        public ConsumeResult<string, byte[]> Consume(TimeSpan timeout) =>
            queue.Count > 0 ? queue.Dequeue() : null!;

        public void StoreOffset(ConsumeResult<string, byte[]> result) => StoredOffsets.Add(result.Offset.Value);
        public void StoreOffset(TopicPartitionOffset offset) => StoredOffsets.Add(offset.Offset.Value);
        public void Commit(ConsumeResult<string, byte[]> result) => CommittedOffsets.Add(result.Offset.Value);
        public List<TopicPartitionOffset> Commit() => [];

        public void Commit(IEnumerable<TopicPartitionOffset> offsets)
        {
        }

        public void Subscribe(IEnumerable<string> topics)
        {
        }

        public void Subscribe(string topic)
        {
        }

        public void Unsubscribe()
        {
        }

        public void Assign(TopicPartition partition)
        {
        }

        public void Assign(TopicPartitionOffset partition)
        {
        }

        public void Assign(IEnumerable<TopicPartitionOffset> partitions)
        {
        }

        public void Assign(IEnumerable<TopicPartition> partitions)
        {
        }

        public void IncrementalAssign(IEnumerable<TopicPartitionOffset> partitions)
        {
        }

        public void IncrementalAssign(IEnumerable<TopicPartition> partitions)
        {
        }

        public void IncrementalUnassign(IEnumerable<TopicPartition> partitions)
        {
        }

        public void Unassign()
        {
        }

        public void Seek(TopicPartitionOffset tpo)
        {
        }

        public void Pause(IEnumerable<TopicPartition> partitions)
        {
        }

        public void Resume(IEnumerable<TopicPartition> partitions)
        {
        }

        public List<TopicPartitionOffset> Committed(TimeSpan timeout) => [];
        public List<TopicPartitionOffset> Committed(IEnumerable<TopicPartition> partitions, TimeSpan timeout) => [];
        public Offset Position(TopicPartition partition) => Offset.Unset;

        public List<TopicPartitionOffset> OffsetsForTimes(IEnumerable<TopicPartitionTimestamp> timestampsToSearch,
            TimeSpan timeout) => [];

        public WatermarkOffsets GetWatermarkOffsets(TopicPartition topicPartition) => new(Offset.Unset, Offset.Unset);

        public WatermarkOffsets QueryWatermarkOffsets(TopicPartition topicPartition, TimeSpan timeout) =>
            new(Offset.Unset, Offset.Unset);

        public void Close()
        {
        }

        public int AddBrokers(string brokers) => 0;

        public void SetSaslCredentials(string username, string password)
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class InMemorySagaStore : ICheckoutUnitOfWorkFactory
    {
        public Dictionary<Guid, OrderAggregate> Orders
        {
            get;
        } = [];

        public List<OrderDomainEvent> PublishedEvents
        {
            get;
        } = [];

        public Task<ICheckoutUnitOfWork> BeginAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ICheckoutUnitOfWork>(new Unit(this));

        private sealed class Unit(InMemorySagaStore store) : ICheckoutUnitOfWork
        {
            private readonly Dictionary<Guid, OrderAggregate> staged = [];
            private readonly List<OrderDomainEvent> stagedEvents = [];

            public ICartRepository Carts => new NoopCartRepo();
            public IOrderRepository Orders => new OrderRepo(store, staged, stagedEvents);
            public IIdempotencyKeyRepository IdempotencyKeys => throw new NotSupportedException();
            public ISagaCommandOutboxRepository SagaCommandOutbox => new NoopOutboxRepo();

            public Task CommitAsync(CancellationToken cancellationToken = default)
            {
                foreach (var (id, order) in staged)
                {
                    store.Orders[id] = OrderAggregate.Reconstitute(order.Snapshot());
                }

                store.PublishedEvents.AddRange(stagedEvents);
                return Task.CompletedTask;
            }

            public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class OrderRepo(
            InMemorySagaStore store,
            Dictionary<Guid, OrderAggregate> staged,
            List<OrderDomainEvent> stagedEvents) : IOrderRepository
        {
            public Task<OrderAggregate?> GetByIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
                GetLockedByIdAsync(orderId, cancellationToken);

            public Task<OrderAggregate?> GetLockedByIdAsync(Guid orderId, CancellationToken cancellationToken = default)
            {
                if (staged.TryGetValue(orderId, out var s)) return Task.FromResult<OrderAggregate?>(s);
                if (store.Orders.TryGetValue(orderId, out var existing))
                {
                    var copy = OrderAggregate.Reconstitute(existing.Snapshot());
                    staged[orderId] = copy;
                    return Task.FromResult<OrderAggregate?>(copy);
                }

                return Task.FromResult<OrderAggregate?>(null);
            }

            public Task SaveAsync(OrderAggregate order, CancellationToken cancellationToken = default)
            {
                staged[order.Id.Value] = order;
                stagedEvents.AddRange(order.PullEvents());
                return Task.CompletedTask;
            }
        }

        private sealed class NoopCartRepo : ICartRepository
        {
            public Task<Cart> GetOrCreateForUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
                Task.FromResult(Cart.Create(CartId.NewId(), CustomerId.Create(userId).Value, FixedUtcNow).Value);

            public Task<Cart?> GetForUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
                Task.FromResult<Cart?>(null);

            public Task<Cart?> GetLockedForUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
                Task.FromResult<Cart?>(null);

            public Task<Cart?> GetLineOwnerAsync(Guid lineId, CancellationToken cancellationToken = default) =>
                Task.FromResult<Cart?>(null);

            public Task<Cart?> GetLockedByOrderAsync(Guid orderId, CancellationToken cancellationToken = default) =>
                Task.FromResult<Cart?>(null);

            public Task SaveAsync(Cart cart, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }

        private sealed class NoopOutboxRepo : ISagaCommandOutboxRepository
        {
            public Task EnqueueAsync(Guid orderId, IReadOnlyList<OrderLine> lines,
                CancellationToken cancellationToken = default) => Task.CompletedTask;

            public Task EnqueueAuthorizationAsync(Guid orderId, long amountKopecks, string paymentMethodToken,
                CancellationToken cancellationToken = default) => Task.CompletedTask;

            public Task EnqueueReleaseAsync(Guid orderId, CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            public Task EnqueueAllocationAsync(Guid orderId, CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            public Task EnqueueCaptureAsync(Guid orderId, Guid authorizationId,
                CancellationToken cancellationToken = default) => Task.CompletedTask;

            public Task EnqueueVoidAsync(Guid orderId, Guid authorizationId,
                CancellationToken cancellationToken = default) => Task.CompletedTask;
        }
    }

    private sealed class RecordingLeasedOutboxFactory(IReadOnlyList<OutboxMessage> pending) : IOutboxTransactionFactory, ILeasedOutbox
    {
        public int BeginCalls { get; private set; }
        public int ClaimCalls { get; private set; }
        public int CompleteCalls { get; private set; }
        public List<OutboxMessage> CompletedMessages { get; } = [];

        public Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken)
        {
            BeginCalls++;
            throw new InvalidOperationException("Leased outbox must not open long DB transaction.");
        }

        public Task<IReadOnlyList<OutboxMessage>> ClaimAsync(int limit, DateTimeOffset now, Guid leaseId, DateTimeOffset leaseUntil, CancellationToken cancellationToken)
        {
            ClaimCalls++;
            return Task.FromResult(pending);
        }

        public Task CompleteAsync(Guid leaseId, IReadOnlyList<OutboxMessage> messages, CancellationToken cancellationToken)
        {
            CompleteCalls++;
            CompletedMessages.AddRange(messages);
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingOnSecondTransport : IOutboxTransport
    {
        private int calls;
        public Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
        {
            if (++calls == 2) throw new IOException("broker disconnect");
            return Task.FromResult(true);
        }
    }
}
