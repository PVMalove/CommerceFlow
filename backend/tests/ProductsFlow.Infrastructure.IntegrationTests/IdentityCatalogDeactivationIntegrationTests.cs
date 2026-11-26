using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Catalog.Application.OwnerProjection;
using ProductsFlow.Catalog.OutboxWorker;
using ProductsFlow.Catalog.Worker;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Identity.Host.OutboxWorker;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Infrastructure.Outbox;
using ProductsFlow.Identity.Infrastructure.Transactions;
using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.Postgres.Outbox;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>Проверяет протокол деактивации на двух базах PostgreSQL и RabbitMQ.</summary>
public sealed class IdentityCatalogDeactivationIntegrationTests
{
    /// <summary>Не завершает операцию при rollback Catalog, недоступности очереди и ошибке коммита Identity.</summary>
    [Fact]
    public async Task RetriesUntilBothCommitsAndAppliesRedeliveryOnceAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql("identity");
        await using var rabbit = TestInfrastructure.RabbitMq();
        await Task.WhenAll(postgres.StartAsync(), rabbit.StartAsync());
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var ct = deadline.Token;

        await using var identityDb = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(identityDb);
        await ExecuteAsync(identityDb, "CREATE DATABASE catalog", ct);
        var catalogConnection = new NpgsqlConnectionStringBuilder(postgres.GetConnectionString())
            { Database = "catalog" }.ConnectionString;
        await using var catalogDb = NpgsqlDataSource.Create(catalogConnection);
        await using (var context = new CatalogDbContext(
                         new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql(catalogConnection).Options))
        {
            await context.Database.MigrateAsync(ct);
        }

        var owner = User.Register(Email.Create("owner@example.test").Value, "test-hash");
        var admin = User.Register(Email.Create("admin@example.test").Value, "test-hash");
        await using (var unit = await PostgresIdentityUnitOfWork.BeginAsync(identityDb, cancellationToken: ct))
        {
            Assert.True(admin.ChangeRole(Role.Admin).IsSuccess);
            await unit.Users.AddAsync(admin, ct);
            await unit.Users.AddAsync(owner, ct);
            await unit.CommitAsync(ct);
        }

        await IdentityKeycloakRevocationFixture.LinkAsync(identityDb, owner.Id, ct);
        var proofKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var broker = new Uri(rabbit.GetConnectionString());
        var userParts = broker.UserInfo.Split(':', 2);
        var address = new UriBuilder(broker) { UserName = "", Password = "" }.Uri;
        var brokerUser = Uri.UnescapeDataString(userParts[0]);
        var brokerPassword = Uri.UnescapeDataString(userParts[1]);

        var identityBuilder = NewHost();
        identityBuilder.Services.AddIdentityOutboxWorker(postgres.GetConnectionString(), options =>
        {
            options.Address = address;
            options.Username = brokerUser;
            options.Password = brokerPassword;
            options.DeactivationProofKey = proofKey;
            options.ReconnectDelay = TimeSpan.FromMilliseconds(100);
            options.PollInterval = TimeSpan.FromMilliseconds(25);
        });
        using var identityHost = identityBuilder.Build();
        await identityHost.StartAsync(ct);
        await identityHost.Services.GetRequiredService<IdentityDeactivationWorker>().Started.WaitAsync(ct);
        var workflow = identityHost.Services.GetRequiredService<IdentityDeactivationService>();
        var confirmations = identityHost.Services.GetRequiredService<CatalogBarrierConfirmationHandler>();

        Assert.Equal("identity_admin_required", (await workflow.RequestAsync(admin.Id, owner.Id, ct)).Error.Code);
        Assert.Equal("cannot_deactivate_self", (await workflow.RequestAsync(admin.Id, admin.Id, ct)).Error.Code);

        var created = await workflow.RequestAsync(owner.Id, admin.Id, ct);
        Assert.True(created.IsSuccess);
        var operationId = created.Value;
        Assert.Equal(operationId, (await workflow.RequestAsync(owner.Id, admin.Id, ct)).Value);
        var waiting = await ReadUserAsync(identityDb, owner.Id, ct);
        Assert.False(waiting.IsActive);
        Assert.Equal(operationId, waiting.PendingDeactivationId);
        Assert.True(waiting.Activate().IsFailure);
        await WaitForAsync(async () => await ScalarAsync<bool>(identityDb, """
            SELECT EXISTS (SELECT 1 FROM outbox_messages
              WHERE event_type = 'user.deactivation_requested.v1' AND attempts > 0 AND published_at IS NULL)
            """, ct), ct);
        Assert.True(await IdentityKeycloakRevocationFixture.AcknowledgeAsync(identityDb, ct));
        Assert.Equal(operationId, (await ReadUserAsync(identityDb, owner.Id, ct)).PendingDeactivationId);
        Assert.Equal(0L, await CountEventsAsync(identityDb, "user.deactivated.v1", ct));

        var projectionBuilder = NewHost();
        projectionBuilder.Services.AddCatalogProjectionWorker(catalogConnection, options =>
        {
            options.Address = address;
            options.Username = brokerUser;
            options.Password = brokerPassword;
            options.DeactivationProofKey = proofKey;
            options.ReconnectDelay = TimeSpan.FromMilliseconds(100);
            options.RetryStages = new Dictionary<string, int> { ["retry.fast"] = 500 };
        });
        var failure = new FailConfirmationAppend();
        projectionBuilder.Services.AddScoped<ITransactionalEventOutbox>(services =>
            new InterceptedOutbox(services.GetRequiredService<PostgresTransactionalEventOutbox<CatalogDbContext>>(), failure));
        using var projectionHost = projectionBuilder.Build();
        await projectionHost.StartAsync(ct);
        await projectionHost.Services.GetRequiredService<CatalogOwnerProjectionWorker>().Started.WaitAsync(ct);
        await failure.Appended.Task.WaitAsync(ct);

        Assert.Equal(0L, await CountEventsAsync(catalogDb, OwnerBarrierProof.EventType, ct));
        Assert.Equal(operationId, (await ReadUserAsync(identityDb, owner.Id, ct)).PendingDeactivationId);
        failure.Release.TrySetResult();
        await failure.Retried.Task.WaitAsync(ct);
        Assert.Equal(0L, await CountEventsAsync(catalogDb, OwnerBarrierProof.EventType, ct));
        Assert.Equal(0L, await ScalarAsync<long>(catalogDb, """
            SELECT count(*) FROM owner_read_model WHERE NOT is_active
            """, ct));
        failure.CommitRetry.TrySetResult();
        await WaitForAsync(async () => await CountEventsAsync(catalogDb, OwnerBarrierProof.EventType, ct) == 1L, ct);
        Assert.Equal(operationId, (await ReadUserAsync(identityDb, owner.Id, ct)).PendingDeactivationId);
        var projection = projectionHost.Services.GetRequiredService<ICommandHandler<ApplyIdentityEventCommand>>();
        var requestBody = await ScalarAsync<string>(identityDb,
            "SELECT payload::text FROM outbox_messages WHERE event_type = 'user.deactivation_requested.v1'", ct);
        var requestId = await ScalarAsync<long>(identityDb,
            "SELECT id FROM outbox_messages WHERE event_type = 'user.deactivation_requested.v1'", ct);
        var request = new IncomingEvent(System.Text.Encoding.UTF8.GetBytes(requestBody),
            requestId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            OwnerBarrierProof.RequestEventType, "catalog.user-events", new Dictionary<string, string>());
        Assert.True((await projection.Handle(new ApplyIdentityEventCommand(request), ct)).IsSuccess);
        Assert.Equal(1L, await CountEventsAsync(catalogDb, OwnerBarrierProof.EventType, ct));

        await ExecuteAsync(identityDb, """
            CREATE FUNCTION reject_final_deactivation() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF NEW.event_type = 'user.deactivated.v1' THEN RAISE EXCEPTION 'test final outbox failure'; END IF;
              RETURN NEW;
            END;
            $$;
            CREATE TRIGGER reject_final_deactivation BEFORE INSERT ON outbox_messages
              FOR EACH ROW EXECUTE FUNCTION reject_final_deactivation();
            """, ct);
        var outboxBuilder = NewHost();
        outboxBuilder.Services.AddCatalogOutboxWorker(catalogConnection, options =>
        {
            options.Address = address;
            options.Username = brokerUser;
            options.Password = brokerPassword;
            options.PollInterval = TimeSpan.FromMilliseconds(25);
            options.ReconnectDelay = TimeSpan.FromMilliseconds(100);
        });
        using var outboxHost = outboxBuilder.Build();
        await outboxHost.StartAsync(ct);
        await outboxHost.Services.GetRequiredService<CatalogOutboxWorker>().Started.WaitAsync(ct);

        var connectionFactory = new RabbitMQ.Client.ConnectionFactory { Uri = broker };
        await using var brokerObserver = await connectionFactory.CreateConnectionAsync(ct);
        await using var channel = await brokerObserver.CreateChannelAsync(cancellationToken: ct);
        await WaitForAsync(async () =>
            (await channel.QueueDeclarePassiveAsync($"{OwnerBarrierProof.ConfirmationQueue}.retry.5s", ct))
            .MessageCount > 0, ct);
        Assert.Equal(operationId, (await ReadUserAsync(identityDb, owner.Id, ct)).PendingDeactivationId);
        Assert.Equal(0L, await CountEventsAsync(identityDb, "user.deactivated.v1", ct));

        await ExecuteAsync(identityDb, "DROP TRIGGER reject_final_deactivation ON outbox_messages", ct);
        await WaitForAsync(async () => (await ReadUserAsync(identityDb, owner.Id, ct)).PendingDeactivationId is null, ct);
        Assert.False((await ReadUserAsync(identityDb, owner.Id, ct)).IsActive);
        Assert.Equal(1L, await CountEventsAsync(identityDb, "user.deactivated.v1", ct));

        var body = await ScalarAsync<string>(catalogDb,
            "SELECT payload::text FROM outbox_messages WHERE event_type = 'catalog.owner_write_barrier_committed.v1'", ct);
        var duplicate = new IncomingEvent(System.Text.Encoding.UTF8.GetBytes(body), "new-delivery-id",
            OwnerBarrierProof.EventType, OwnerBarrierProof.ConfirmationQueue, new Dictionary<string, string>());
        Assert.False(await confirmations.ApplyConfirmationAsync(duplicate, ct));
        Assert.Equal(1L, await CountEventsAsync(identityDb, "user.deactivated.v1", ct));

        await outboxHost.StopAsync(ct);
        await using (var unit = await PostgresIdentityUnitOfWork.BeginAsync(identityDb, cancellationToken: ct))
        {
            var stored = await unit.Users.GetForUpdateAsync(owner.Id, ct);
            Assert.True(stored!.Activate().IsSuccess);
            await unit.Users.SaveAsync(stored, ct);
            await unit.CommitAsync(ct);
        }

        var secondOperation = (await workflow.RequestAsync(owner.Id, admin.Id, ct)).Value;
        Assert.NotEqual(operationId, secondOperation);
        Assert.False(await confirmations.ApplyConfirmationAsync(duplicate, ct));
        var tamperedBody = body.Replace(operationId.ToString("D"), secondOperation.ToString("D"), StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            confirmations.ApplyConfirmationAsync(duplicate with { Body = System.Text.Encoding.UTF8.GetBytes(tamperedBody) }, ct));

        Assert.Equal(secondOperation, (await ReadUserAsync(identityDb, owner.Id, ct)).PendingDeactivationId);
        Assert.Equal(1L, await CountEventsAsync(identityDb, "user.deactivated.v1", ct));

        await projectionHost.StopAsync(ct);
        await identityHost.StopAsync(ct);
    }

    /// <summary>Устаревшая запись роли или пароля не отменяет ожидающую деактивацию.</summary>
    [Fact]
    public async Task RejectsStaleAggregateAfterADeactivationRequestAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);
        var user = User.Register(Email.Create("owner@example.test").Value, "test-hash");
        await using (var add = await PostgresIdentityUnitOfWork.BeginAsync(source))
        {
            await add.Users.AddAsync(user);
            await add.CommitAsync();
        }

        var stale = await ReadUserAsync(source, user.Id, CancellationToken.None);
        await using (var deactivate = await PostgresIdentityUnitOfWork.BeginAsync(source))
        {
            var current = await deactivate.Users.GetForUpdateAsync(user.Id);
            Assert.True(current!.Deactivate().IsSuccess);
            await deactivate.Users.SaveAsync(current);
            await deactivate.CommitAsync();
        }

        Assert.True(stale.ChangeRole(Role.Admin).IsSuccess);
        await using (var update = await PostgresIdentityUnitOfWork.BeginAsync(source))
        {
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => update.Users.SaveAsync(stale));
        }

        var stored = await ReadUserAsync(source, user.Id, CancellationToken.None);
        Assert.Equal(Role.User, stored.Role);
        Assert.NotNull(stored.PendingDeactivationId);
        Assert.False(stored.IsActive);
    }

    /// <summary>Повторно выдаёт просроченную аренду и игнорирует завершение старого издателя.</summary>
    [Fact]
    public async Task ExpiredOutboxLeaseCanBeReissuedAndOldOutcomeCannotOverwriteItAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);
        await using (var unit = await PostgresIdentityUnitOfWork.BeginAsync(source))
        {
            await unit.Users.AddAsync(User.Register(Email.Create("lease@example.test").Value, "test-hash"));
            await unit.CommitAsync();
        }

        var outbox = new IdentityLeasedOutbox(source);
        var now = DateTimeOffset.UtcNow;
        var firstLease = Guid.NewGuid();
        var secondLease = Guid.NewGuid();
        var first = Assert.Single(await outbox.ClaimAsync(1, now, firstLease, now.AddSeconds(5), default));
        Assert.Empty(await outbox.ClaimAsync(1, now, secondLease, now.AddSeconds(10), default));
        var second = Assert.Single(await outbox.ClaimAsync(1, now.AddSeconds(6), secondLease, now.AddSeconds(10), default));
        Assert.Equal(first.Id, second.Id);
        await outbox.CompleteAsync(firstLease, [first with { PublishedAt = now }], default);
        Assert.Equal(0L, await ScalarAsync<long>(source,
            "SELECT count(*) FROM outbox_messages WHERE published_at IS NOT NULL", default));
        await outbox.CompleteAsync(secondLease, [second with { PublishedAt = now.AddSeconds(7) }], default);
        Assert.Equal(1L, await ScalarAsync<long>(source,
            "SELECT count(*) FROM outbox_messages WHERE lease_id IS NULL AND published_at IS NOT NULL", default));
    }

    private static HostApplicationBuilder NewHost()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        return builder;
    }

    private static async Task<User> ReadUserAsync(NpgsqlDataSource source, Guid id, CancellationToken ct)
    {
        await using var unit = await PostgresIdentityUnitOfWork.BeginAsync(source, cancellationToken: ct);
        return (await unit.Users.GetByIdAsync(id, ct))!;
    }

    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql, CancellationToken ct)
    {
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlDataSource source, string sql, CancellationToken ct)
    {
        await using var command = source.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync(ct))!;
    }

    private static async Task<long> CountEventsAsync(NpgsqlDataSource source, string type, CancellationToken ct)
    {
        await using var command = source.CreateCommand("SELECT count(*) FROM outbox_messages WHERE event_type = @type");
        command.Parameters.AddWithValue("type", type);
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }

    private static async Task WaitForAsync(Func<Task<bool>> check, CancellationToken ct)
    {
        while (!await check())
        {
            await Task.Delay(30, ct);
        }
    }

    private sealed class FailConfirmationAppend
    {
        public TaskCompletionSource Appended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Retried { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CommitRetry { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Attempts;
    }

    private sealed class InterceptedOutbox(
        PostgresTransactionalEventOutbox<CatalogDbContext> inner, FailConfirmationAppend failure) : ITransactionalEventOutbox
    {
        public async Task AppendAsync(IReadOnlyList<IDomainEvent> events, string? traceContext,
            CancellationToken cancellationToken)
        {
            await inner.AppendAsync(events, traceContext, cancellationToken);
            if (Interlocked.Increment(ref failure.Attempts) == 1)
            {
                failure.Appended.TrySetResult();
                await failure.Release.Task.WaitAsync(cancellationToken);
                throw new IOException("Simulated Catalog failure after writing the confirmation.");
            }

            failure.Retried.TrySetResult();
            await failure.CommitRetry.Task.WaitAsync(cancellationToken);
        }
    }
}
