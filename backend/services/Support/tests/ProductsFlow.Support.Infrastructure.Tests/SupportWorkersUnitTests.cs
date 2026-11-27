using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Support.Host.Migrator;
using ProductsFlow.Support.Host.TelegramWorker;
using ProductsFlow.Support.Host.TicketWorker;
using ProductsFlow.Support.Host.VoiceWorker;
using ProductsFlow.Support.Realtime.Redis;
using ProductsFlow.Support.Telegram;
using StackExchange.Redis;

namespace ProductsFlow.Support.Infrastructure.Tests;

/// <summary>
/// Автономные unit-тесты всех 4 не-веб хостов Support (<c>TicketWorker</c>, <c>VoiceWorker</c>,
/// <c>TelegramWorker</c>, <c>Migrator</c>) без Docker.
/// </summary>
public sealed class SupportWorkersUnitTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 11, 27, 14, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Проверяет ретрансляцию пакета Outbox в <see cref="SupportTicketOutboxRelayService"/>:
    /// доставленное сообщение получает <c>PublishedAt</c>, неуспешное откладывается с экспоненциальным backoff до 5 минут.
    /// </summary>
    [Fact]
    public async Task TicketOutboxRelayPublishesDeliveredAndReschedulesFailedWithBoundedBackoff()
    {
        var deliveredMsg = new OutboxMessage(1, "Ticket", Guid.NewGuid(), "ticket.created.v1", new Dictionary<string, object?>(), BaseUtc);
        var failedMsg = new OutboxMessage(2, "Ticket", Guid.NewGuid(), "ticket.status_changed.v1", new Dictionary<string, object?>(), BaseUtc, Attempts: 2);
        var tx = new FakeOutboxTransaction([deliveredMsg, failedMsg]);
        var transport = new FakeOutboxTransport(msg => msg.Id == 1);
        using var metrics = new SupportTicketWorkerMetrics();

        var service = new SupportTicketOutboxRelayService(
            new StaticOptionsMonitor<SupportTicketWorkerOptions>(new SupportTicketWorkerOptions()),
            new FixedTimeProvider(BaseUtc),
            metrics,
            NullLogger<SupportTicketOutboxRelayService>.Instance,
            new FakeOutboxTransactionFactory(tx),
            transport);

        var published = await service.ProcessBatchAsync();

        Assert.Equal(1, published);
        Assert.True(tx.Committed);
        Assert.Equal(2, tx.Saved.Count);
        Assert.Equal(BaseUtc, tx.Saved[0].PublishedAt);
        Assert.Null(tx.Saved[1].PublishedAt);
        Assert.Equal(3, tx.Saved[1].Attempts);
        Assert.Equal(BaseUtc.AddSeconds(8), tx.Saved[1].NextAttemptAt);
        Assert.Equal(TimeSpan.FromMinutes(5), SupportTicketOutboxRelayService.ComputeBackoff(20));
    }

    /// <summary>
    /// Проверяет строгий разбор события <c>user.deleted.v1</c> в <see cref="SupportIdentityDeletionParser"/>.
    /// </summary>
    [Fact]
    public void IdentityDeletionParserValidatesTypeSizeAndUserId()
    {
        var userId = Guid.NewGuid();
        var bodyUserId = Encoding.UTF8.GetBytes("{\"user_id\":\"" + userId.ToString("D") + "\"}");
        var bodyLegacyId = Encoding.UTF8.GetBytes("{\"id\":\"" + userId.ToString("D") + "\"}");

        Assert.Equal(userId, SupportIdentityDeletionParser.ParseUserId("user.deleted.v1", bodyUserId));
        Assert.Equal(userId, SupportIdentityDeletionParser.ParseUserId("user.deleted.v1", bodyLegacyId));
        Assert.Throws<InvalidDataException>(() => SupportIdentityDeletionParser.ParseUserId("user.created.v1", bodyUserId));
        Assert.Throws<InvalidDataException>(() => SupportIdentityDeletionParser.ParseUserId("user.deleted.v1", Encoding.UTF8.GetBytes("{\"user_id\":\"00000000-0000-0000-0000-000000000000\"}")));
        Assert.Throws<InvalidDataException>(() => SupportIdentityDeletionParser.ParseUserId("user.deleted.v1", new byte[SupportIdentityDeletionParser.MaxPayloadBytes + 1]));
    }

    /// <summary>
    /// Проверяет дедупликацию ID из Redis Streams + PostgreSQL fallback и устойчивость к <see cref="RedisException"/>
    /// в <see cref="SupportVoiceTranscriptionService"/>.
    /// </summary>
    [Fact]
    public async Task VoiceWorkerDeduplicatesSignalsAndFallsBackToPostgresWhenRedisFails()
    {
        var sharedId = Guid.NewGuid();
        var redisOnlyId = Guid.NewGuid();
        var dbOnlyId = Guid.NewGuid();
        var processor = new FakeVoiceProcessor([sharedId, dbOnlyId]);
        var services = new ServiceCollection();
        services.AddScoped<ISupportVoiceJobProcessor>(_ => processor);
        await using var provider = services.BuildServiceProvider();

        var redis = new FakeRedisTransport([sharedId, redisOnlyId]);
        var clock = new FixedTimeProvider(BaseUtc);
        using var metrics = new SupportVoiceWorkerMetrics();

        var worker = new SupportVoiceTranscriptionService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            redis,
            new StaticOptionsMonitor<SupportVoiceWorkerOptions>(new SupportVoiceWorkerOptions { FallbackScanIntervalSeconds = 10 }),
            clock,
            metrics,
            NullLogger<SupportVoiceTranscriptionService>.Instance);

        var firstCount = await worker.RunCycleAsync();
        Assert.Equal(3, firstCount);
        Assert.Equal([sharedId, redisOnlyId, dbOnlyId], processor.Processed);

        // При падении Redis и истечении интервала fallback воркер продолжает обрабатывать заявки из PostgreSQL
        processor.Processed.Clear();
        redis.ThrowOnRead = true;
        clock.Advance(TimeSpan.FromSeconds(15));
        var fallbackCount = await worker.RunCycleAsync();
        Assert.Equal(2, fallbackCount);
        Assert.Equal([sharedId, dbOnlyId], processor.Processed);
    }

    /// <summary>
    /// Проверяет строгий порядок <c>UpdateId</c>, продвижение <c>CurrentOffset</c> и отправку уведомлений
    /// в <see cref="SupportTelegramPollingService"/> и <see cref="SupportTelegramNotificationService"/>.
    /// </summary>
    [Fact]
    public async Task TelegramWorkersOrderUpdatesAdvanceOffsetAndDispatchNotifications()
    {
        var handledIds = new List<long>();
        var services = new ServiceCollection();
        services.AddScoped<ISupportTelegramUpdateHandler>(_ => new FakeTelegramUpdateHandler(handledIds));
        services.AddScoped<ISupportTelegramNotificationDispatcher>(_ => new FakeTelegramDispatcher(3));
        await using var provider = services.BuildServiceProvider();

        var bot = new FakeTelegramBotClient(
            isEnabled: true,
            updates:
            [
                new TelegramBotUpdate(20, null),
                new TelegramBotUpdate(18, null),
                new TelegramBotUpdate(19, null)
            ]);

        using var metrics = new SupportTelegramWorkerMetrics();
        var options = new StaticOptionsMonitor<SupportTelegramWorkerOptions>(new SupportTelegramWorkerOptions());

        var polling = new SupportTelegramPollingService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            bot,
            options,
            new FixedTimeProvider(BaseUtc),
            metrics,
            NullLogger<SupportTelegramPollingService>.Instance);

        var processed = await polling.PollOnceAsync();
        Assert.Equal(3, processed);
        Assert.Equal([18L, 19L, 20L], handledIds);
        Assert.Equal(21L, polling.CurrentOffset);

        var notifications = new SupportTelegramNotificationService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            bot,
            options,
            new FixedTimeProvider(BaseUtc),
            metrics,
            NullLogger<SupportTelegramNotificationService>.Instance);

        Assert.Equal(3, await notifications.DispatchOnceAsync());

        // При отключённом боте (пустой токен) оба воркера корректно возвращают 0
        var disabledBot = new FakeTelegramBotClient(isEnabled: false, updates: []);
        var disabledPolling = new SupportTelegramPollingService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            disabledBot,
            options,
            new FixedTimeProvider(BaseUtc),
            metrics,
            NullLogger<SupportTelegramPollingService>.Instance);
        Assert.Equal(0, await disabledPolling.PollOnceAsync());

        // Проверяем разбор всех 3 флагов мигратора
        var allFlags = SupportMigratorCommand.Parse(["--migrate", "--prepare-audio", "--import-python-history"]);
        Assert.True(allFlags.RunPostgresMigrations);
        Assert.True(allFlags.PrepareAudioBucket);
        Assert.True(allFlags.ImportPythonHistory);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset current = utcNow;
        public override DateTimeOffset GetUtcNow() => this.current;
        public void Advance(TimeSpan delta) => this.current = this.current.Add(delta);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class FakeOutboxTransactionFactory(IOutboxTransaction tx) : IOutboxTransactionFactory
    {
        public Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken) => Task.FromResult(tx);
    }

    private sealed class FakeOutboxTransaction(IReadOnlyList<OutboxMessage> pending) : IOutboxTransaction
    {
        public List<OutboxMessage> Saved { get; } = [];
        public bool Committed { get; private set; }
        public Task<IReadOnlyList<OutboxMessage>> ClaimUnpublishedAsync(int limit, DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(pending);
        public Task SaveAsync(OutboxMessage message, CancellationToken cancellationToken) { Saved.Add(message); return Task.CompletedTask; }
        public Task CommitAsync(CancellationToken cancellationToken) { Committed = true; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeOutboxTransport(Func<OutboxMessage, bool> predicate) : IOutboxTransport
    {
        public Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken) => Task.FromResult(predicate(message));
    }

    private sealed class FakeRedisTransport(IReadOnlyList<Guid> signals) : ISupportRedisTransport
    {
        public bool ThrowOnRead { get; set; }
        public Task SignalVoiceAsync(Guid intakeId) => Task.CompletedTask;
        public Task<IReadOnlyList<Guid>> ReadVoiceAsync() => ThrowOnRead
            ? Task.FromException<IReadOnlyList<Guid>>(new RedisException("redis down"))
            : Task.FromResult(signals);
        public Task PublishBoardChangedAsync() => Task.CompletedTask;
        public Task<ChannelMessageQueue> SubscribeToBoardAsync() => throw new NotSupportedException();
    }

    private sealed class FakeVoiceProcessor(IReadOnlyList<Guid> due) : ISupportVoiceJobProcessor
    {
        public List<Guid> Processed { get; } = [];
        public Task<IReadOnlyList<Guid>> ReadDueAsync(CancellationToken cancellationToken = default) => Task.FromResult(due);
        public Task ProcessAsync(Guid intakeId, CancellationToken cancellationToken = default) { Processed.Add(intakeId); return Task.CompletedTask; }
    }

    private sealed class FakeTelegramBotClient(bool isEnabled, TelegramBotUpdate[] updates) : ISupportTelegramBotClient
    {
        public bool IsEnabled => isEnabled;
        public Task<TelegramBotUpdate[]> GetUpdatesAsync(long offset, CancellationToken cancellationToken = default) => Task.FromResult(updates);
        public Task SendMessageAsync(long chatId, string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<MemoryStream?> DownloadFileAsync(string fileId, CancellationToken cancellationToken = default) => Task.FromResult<MemoryStream?>(null);
    }

    private sealed class FakeTelegramUpdateHandler(List<long> handledIds) : ISupportTelegramUpdateHandler
    {
        public Task HandleUpdateAsync(TelegramBotUpdate update, CancellationToken cancellationToken = default) { handledIds.Add(update.UpdateId); return Task.CompletedTask; }
    }

    private sealed class FakeTelegramDispatcher(int sent) : ISupportTelegramNotificationDispatcher
    {
        public Task<int> DispatchPendingAsync(CancellationToken cancellationToken = default) => Task.FromResult(sent);
    }
}
