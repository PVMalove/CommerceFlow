using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.RabbitMq.Outbox;
using ProductsFlow.Persistence.Postgres.Outbox;
using ProductsFlow.Support.Application.Intakes;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Persistence.Postgres;
using ProductsFlow.Support.Realtime.Redis;
using RabbitMQ.Client;

namespace ProductsFlow.Support.Host.TicketWorker;

/// <summary>
/// Параметры подключения к RabbitMQ для ретрансляции Transactional Outbox хоста <c>Host.TicketWorker</c>.
/// </summary>
public sealed class SupportTicketRabbitMqOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "RabbitMq";

    /// <summary>
    /// Адрес брокера RabbitMQ (<c>amqp://...</c> или <c>amqps://...</c>). Если не задан, публикация откладывается.
    /// </summary>
    public Uri? Address { get; set; }

    /// <summary>
    /// Имя пользователя RabbitMQ.
    /// </summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// Пароль пользователя RabbitMQ.
    /// </summary>
    public string Password { get; set; } = string.Empty;
}

/// <summary>
/// Фабрика транзакций PostgreSQL Outbox Support с ленивой инициализацией <see cref="NpgsqlDataSource"/>
/// и фиксированным <c>SearchPath = "support,public"</c>.
/// </summary>
/// <param name="options">Параметры PostgreSQL Support.</param>
public sealed class SupportPostgresOutboxTransactionFactory(
    IOptions<SupportPostgresOptions> options) : IOutboxTransactionFactory, ILeasedOutbox, IDisposable
{
    private readonly Lazy<NpgsqlDataSource> dataSource = new(
        () => NpgsqlDataSource.Create(options.Value.BuildEffectiveConnectionString()),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <inheritdoc />
    public Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken) =>
        new PostgresOutboxFactory(this.dataSource.Value).BeginAsync(cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<OutboxMessage>> ClaimAsync(
        int limit,
        DateTimeOffset now,
        Guid leaseId,
        DateTimeOffset leaseUntil,
        CancellationToken cancellationToken) =>
        new PostgresOutboxFactory(this.dataSource.Value).ClaimAsync(limit, now, leaseId, leaseUntil, cancellationToken);

    /// <inheritdoc />
    public Task CompleteAsync(
        Guid leaseId,
        IReadOnlyList<OutboxMessage> messages,
        CancellationToken cancellationToken) =>
        new PostgresOutboxFactory(this.dataSource.Value).CompleteAsync(leaseId, messages, cancellationToken);

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.dataSource.IsValueCreated)
        {
            this.dataSource.Value.Dispose();
        }
    }
}

/// <summary>
/// Ленивый отказоустойчивый транспорт публикации Outbox Support в RabbitMQ (exchange <c>productsflow.events</c>)
/// с автоматическим переподключением и publisher confirms.
/// </summary>
/// <param name="optionsMonitor">Динамические параметры RabbitMQ.</param>
/// <param name="transportFactory">Фабрика транспорта с publisher confirms.</param>
/// <param name="logger">Структурированный журнал.</param>
public sealed class SupportRabbitMqOutboxTransport(
    IOptionsMonitor<SupportTicketRabbitMqOptions> optionsMonitor,
    RabbitMqOutboxTransportFactory transportFactory,
    ILogger<SupportRabbitMqOutboxTransport> logger) : IOutboxTransport, IAsyncDisposable, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private IConnection? connection;
    private RabbitMqOutboxTransport? inner;
    private int disposed;

    /// <inheritdoc />
    public async Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var options = optionsMonitor.CurrentValue;
        if (options.Address is null)
        {
            return false;
        }

        await this.gate.WaitAsync(cancellationToken);
        try
        {
            var transport = await EnsureTransportAsync(options, cancellationToken);
            if (transport is null)
            {
                return false;
            }

            var delivered = await transport.PublishAsync(message, cancellationToken);
            if (!delivered && !transport.IsOpen)
            {
                await ResetCoreAsync();
            }

            return delivered;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            SupportTicketWorkerLog.OutboxTransportFailed(logger, exception);
            await ResetCoreAsync();
            return false;
        }
        finally
        {
            this.gate.Release();
        }
    }

    private async Task<RabbitMqOutboxTransport?> EnsureTransportAsync(
        SupportTicketRabbitMqOptions options,
        CancellationToken cancellationToken)
    {
        if (this.connection is { IsOpen: true } && this.inner is { IsOpen: true })
        {
            return this.inner;
        }

        await ResetCoreAsync();

        var amqpUri = new UriBuilder(options.Address!)
        {
            Scheme = options.Address!.Scheme is "amqps" or "rabbitmqs" ? "amqps" : "amqp"
        }.Uri;

        var factory = new ConnectionFactory
        {
            Uri = amqpUri,
            UserName = options.Username,
            Password = options.Password,
            RequestedConnectionTimeout = TimeSpan.FromSeconds(10),
            AutomaticRecoveryEnabled = false
        };

        this.connection = await factory.CreateConnectionAsync(cancellationToken);
        await using (var topology = await this.connection.CreateChannelAsync(cancellationToken: cancellationToken))
        {
            await topology.ExchangeDeclareAsync(
                Outbox.EventsExchange,
                ExchangeType.Topic,
                durable: true,
                cancellationToken: cancellationToken);
        }

        this.inner = await transportFactory.CreateAsync(this.connection, cancellationToken);
        return this.inner;
    }

    private async Task ResetCoreAsync()
    {
        if (this.inner is not null)
        {
            await this.inner.DisposeAsync();
            this.inner = null;
        }

        if (this.connection is not null)
        {
            await this.connection.DisposeAsync();
            this.connection = null;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref this.disposed, 1) != 0)
        {
            return;
        }

        await this.gate.WaitAsync();
        try
        {
            await ResetCoreAsync();
        }
        finally
        {
            this.gate.Release();
            this.gate.Dispose();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref this.disposed, 1) != 0)
        {
            return;
        }

        this.gate.Wait();
        try
        {
            ResetCoreAsync().GetAwaiter().GetResult();
        }
        finally
        {
            this.gate.Release();
            this.gate.Dispose();
        }
    }
}

/// <summary>
/// Фоновый процессор готовых заявок (<see cref="IntakeStatus.Ready"/>): атомарно захватывает строки
/// через <c>FOR UPDATE SKIP LOCKED</c>, создаёт доменный агрегат <see cref="Ticket"/>, записывает доменные
/// события в <c>support.outbox_messages</c>, планирует Telegram-уведомление и публикует сигнал доски в Redis.
/// </summary>
/// <param name="connections">Фабрика подключений PostgreSQL Support.</param>
/// <param name="redis">Транспорт Redis Pub/Sub для уведомления операторов.</param>
/// <param name="optionsMonitor">Динамические параметры воркера тикетов.</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="logger">Структурированный журнал.</param>
public sealed class SupportReadyIntakeProcessorService(
    ISupportPostgresConnectionFactory connections,
    ISupportRedisTransport redis,
    IOptionsMonitor<SupportTicketWorkerOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<SupportReadyIntakeProcessorService> logger) : BackgroundService
{
    private const int IntakeBatchSize = 16;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var options = optionsMonitor.CurrentValue;
            if (!options.Enabled)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(options.OutboxPollIntervalMs), clock, stoppingToken);
                continue;
            }

            try
            {
                var processed = await ProcessBatchAsync(stoppingToken);
                if (processed == 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(options.OutboxPollIntervalMs), clock, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                SupportTicketWorkerLog.IntakeCycleFailed(logger, exception, options.ReconnectDelaySeconds);
                await Task.Delay(TimeSpan.FromSeconds(options.ReconnectDelaySeconds), clock, stoppingToken);
            }
        }
    }

    internal async Task<int> ProcessBatchAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await connections.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var intakes = new List<ReadyIntake>();
        await using (var select = new NpgsqlCommand(
            """
            SELECT "Id", "AuthorId", "Subject", "Text", "TelegramChatId"
            FROM support.intakes
            WHERE "Status" = @ready
            ORDER BY "CreatedAt", "Id"
            LIMIT @limit
            FOR UPDATE SKIP LOCKED
            """,
            connection,
            transaction))
        {
            select.Parameters.AddWithValue("ready", (int)IntakeStatus.Ready);
            select.Parameters.AddWithValue("limit", IntakeBatchSize);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                intakes.Add(new ReadyIntake(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetInt64(4)));
            }
        }

        if (intakes.Count == 0)
        {
            return 0;
        }

        var boardChanged = false;
        var now = clock.GetUtcNow();
        foreach (var intake in intakes)
        {
            var created = Ticket.Create(intake.AuthorId, intake.Subject, intake.Text, now);
            Guid? ticketId = null;
            if (created.IsSuccess)
            {
                var ticket = created.Value;
                ticketId = ticket.Id;
                var stateJson = JsonSerializer.Serialize(ticket.Snapshot());

                await using (var insertTicket = new NpgsqlCommand(
                    """
                    INSERT INTO support.tickets ("Id", "AuthorId", "Subject", "CreatedAt", "Status", "Version", "State")
                    VALUES (@id, @authorId, @subject, @createdAt, @status, 1, @state)
                    """,
                    connection,
                    transaction))
                {
                    insertTicket.Parameters.AddWithValue("id", ticket.Id);
                    insertTicket.Parameters.AddWithValue("authorId", (object?)ticket.AuthorId ?? DBNull.Value);
                    insertTicket.Parameters.AddWithValue("subject", ticket.Subject);
                    insertTicket.Parameters.AddWithValue("createdAt", ticket.CreatedAt);
                    insertTicket.Parameters.AddWithValue("status", (int)ticket.Status);
                    insertTicket.Parameters.Add(new NpgsqlParameter("state", NpgsqlDbType.Jsonb) { Value = stateJson });
                    await insertTicket.ExecuteNonQueryAsync(cancellationToken);
                }

                await using (var updateIntake = new NpgsqlCommand(
                    """
                    UPDATE support.intakes
                    SET "Status" = @created, "TicketId" = @ticketId, "Text" = NULL
                    WHERE "Id" = @id
                    """,
                    connection,
                    transaction))
                {
                    updateIntake.Parameters.AddWithValue("created", (int)IntakeStatus.Created);
                    updateIntake.Parameters.AddWithValue("ticketId", ticket.Id);
                    updateIntake.Parameters.AddWithValue("id", intake.Id);
                    await updateIntake.ExecuteNonQueryAsync(cancellationToken);
                }

                await AppendOutboxEventsAsync(connection, transaction, ticket.PullEvents(), cancellationToken);
                boardChanged = true;
            }
            else
            {
                await using var failIntake = new NpgsqlCommand(
                    """
                    UPDATE support.intakes
                    SET "Status" = @failed, "FailureCode" = 'invalid_ticket', "Text" = NULL
                    WHERE "Id" = @id
                    """,
                    connection,
                    transaction);
                failIntake.Parameters.AddWithValue("failed", (int)IntakeStatus.Failed);
                failIntake.Parameters.AddWithValue("id", intake.Id);
                await failIntake.ExecuteNonQueryAsync(cancellationToken);
            }

            if (intake.TelegramChatId is { } chatId)
            {
                await using var notify = new NpgsqlCommand(
                    """
                    INSERT INTO support.telegram_notifications ("IntakeId", "AuthorId", "ChatId", "TicketId", "Attempts", "AvailableAt")
                    VALUES (@intakeId, @authorId, @chatId, @ticketId, 0, @availableAt)
                    ON CONFLICT ("IntakeId") DO NOTHING
                    """,
                    connection,
                    transaction);
                notify.Parameters.AddWithValue("intakeId", intake.Id);
                notify.Parameters.AddWithValue("authorId", intake.AuthorId);
                notify.Parameters.AddWithValue("chatId", chatId);
                notify.Parameters.AddWithValue("ticketId", (object?)ticketId ?? DBNull.Value);
                notify.Parameters.AddWithValue("availableAt", now);
                await notify.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);

        if (boardChanged)
        {
            try
            {
                await redis.PublishBoardChangedAsync();
            }
            catch (Exception exception)
            {
                SupportTicketWorkerLog.BoardPublishFailed(logger, exception);
            }
        }

        return intakes.Count;
    }

    private static Task AppendOutboxEventsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        IReadOnlyList<IDomainEvent> events,
        CancellationToken cancellationToken) =>
        PostgresEventOutbox.AppendAsync(connection, transaction, events, Activity.Current?.Id, cancellationToken);

    private sealed record ReadyIntake(Guid Id, Guid AuthorId, string Subject, string Text, long? TelegramChatId);
}
