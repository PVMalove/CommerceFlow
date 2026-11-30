using System.Net.WebSockets;
using System.Text;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Security.Identity.Abstractions;
using ProductsFlow.Support.Api.Http;
using ProductsFlow.Support.Application.Identity;
using ProductsFlow.Support.Application.Realtime;
using ProductsFlow.Support.Application.Tickets;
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
    /// Проверяет, что <see cref="SupportTicketOutboxRelayService"/> использует <see cref="ILeasedOutbox"/>
    /// (короткий claim + пакетный complete без открытой транзакции БД).
    /// </summary>
    [Fact]
    public async Task TicketOutboxRelayUsesLeasedBatchWithoutHoldingDbTransaction()
    {
        var m1 = new OutboxMessage(1, "Ticket", Guid.NewGuid(), "ticket.created.v1", new Dictionary<string, object?>(), BaseUtc);
        var m2 = new OutboxMessage(2, "Ticket", Guid.NewGuid(), "ticket.status_changed.v1", new Dictionary<string, object?>(), BaseUtc, Attempts: 1);
        var leased = new FakeLeasedOutboxFactory([m1, m2]);
        using var metrics = new SupportTicketWorkerMetrics();

        var service = new SupportTicketOutboxRelayService(
            new StaticOptionsMonitor<SupportTicketWorkerOptions>(new SupportTicketWorkerOptions()),
            new FixedTimeProvider(BaseUtc),
            metrics,
            NullLogger<SupportTicketOutboxRelayService>.Instance,
            leased,
            new FakeOutboxTransport(msg => msg.Id == 1));

        var published = await service.ProcessBatchAsync();

        Assert.Equal(1, published);
        Assert.Equal(0, leased.BeginCalls);
        Assert.Equal(1, leased.ClaimCalls);
        Assert.Equal(1, leased.CompleteCalls);
        Assert.Equal(2, leased.Completed.Count);
        Assert.Equal(BaseUtc, leased.Completed[0].PublishedAt);
        Assert.Equal(2, leased.Completed[1].Attempts);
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

    /// <summary>
    /// Проверяет защиту <see cref="SupportRealtime"/> от WebSocket-шторма в Identity/Keycloak:
    /// на burst из 10 событий <c>board.changed</c> выполняется 0 сетевых вызовов <see cref="ISupportIdentity.ResolveAsync"/>
    /// (только локальная проверка JWT), ревалидация профиля срабатывает после интервала 60–70 секунд,
    /// а при истечении JWT сокет закрывается немедленно.
    /// </summary>
    [Fact]
    public async Task SupportRealtimeVerifiesJwtLocallyOnBurstAndRevalidatesProfilePeriodically()
    {
        var clock = new FixedTimeProvider(BaseUtc);
        var identity = new CountingSupportIdentity();
        var verifier = new ToggleAccessTokenVerifier { IsValid = true };
        var signals = new FakeBoardSignals();
        var realtime = new SupportRealtime(signals, identity, verifier, clock);
        using var socket = new RecordingWebSocket();
        var subscription = new ScriptedBoardSubscription(12, frame =>
        {
            if (frame == 11)
            {
                // Смещаем часы за предел 60s + 10s jitter для проверки периодической ревалидации профиля.
                clock.Advance(TimeSpan.FromSeconds(75));
            }
            else if (frame == 12)
            {
                // Имитируем истёкший JWT: локальная проверка должна мгновенно закрыть сокет.
                verifier.IsValid = false;
            }
        });

        await realtime.SendFramesAsync(socket, subscription, "valid-jwt", CancellationToken.None);

        Assert.Equal(11, socket.SentFrames.Count);
        Assert.Equal(12, verifier.Calls);
        Assert.Equal(1, identity.Calls);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, socket.ClosedStatus);
    }

    private sealed class CountingSupportIdentity : ISupportIdentity
    {
        public int Calls { get; private set; }

        public Task<SupportActor?> ResolveAsync(string? token, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<SupportActor?>(new SupportActor(Guid.NewGuid(), IsOperator: true));
        }
    }

    private sealed class ToggleAccessTokenVerifier : IAccessTokenVerifier
    {
        public bool IsValid { get; set; }
        public int Calls { get; private set; }

        public Task<Result<Guid, DomainError>> VerifyAsync(string token, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(IsValid
                ? Result.Success<Guid, DomainError>(Guid.NewGuid())
                : Result.Failure<Guid, DomainError>(DomainError.Unauthorized("expired", "Token expired")));
        }
    }

    private sealed class FakeBoardSignals : ISupportBoardSignals
    {
        public Task<ISupportBoardSubscription?> SubscribeAsync() => Task.FromResult<ISupportBoardSubscription?>(null);
    }

    private sealed class ScriptedBoardSubscription(int maxFrames, Action<int> onBeforeFrame) : ISupportBoardSubscription
    {
        private int count;

        public ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
        {
            count++;
            if (count > maxFrames)
            {
                throw new OperationCanceledException();
            }

            onBeforeFrame(count);
            return ValueTask.FromResult(true);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingWebSocket : WebSocket
    {
        public List<string> SentFrames { get; } = [];
        public WebSocketCloseStatus? ClosedStatus { get; private set; }
        public override WebSocketCloseStatus? CloseStatus => ClosedStatus;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => ClosedStatus.HasValue ? WebSocketState.CloseSent : WebSocketState.Open;
        public override string? SubProtocol => null;
        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            ClosedStatus = closeStatus;
            return Task.CompletedTask;
        }
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            ClosedStatus = closeStatus;
            return Task.CompletedTask;
        }
        public override void Dispose() { }
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            SentFrames.Add(Encoding.UTF8.GetString(buffer.Array!, buffer.Offset, buffer.Count));
            return Task.CompletedTask;
        }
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
