using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Inventory.Application;
using ProductsFlow.Inventory.Application.Reservations;
using ProductsFlow.Inventory.Application.Reservations.Allocate;
using ProductsFlow.Inventory.Application.Reservations.Release;
using ProductsFlow.Inventory.Application.Reservations.Reserve;
using ProductsFlow.Inventory.Application.Stock.AdjustStock;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Inventory.Infrastructure;
using ProductsFlow.Inventory.Infrastructure.Persistence;
using ProductsFlow.Inventory.Infrastructure.Transactions;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Persistence.Postgres.Outbox;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверяет прикладные сценарии Inventory через настоящий DI, EF Core и PostgreSQL без ручного SQL.
/// </summary>
public sealed class InventoryApplicationIntegrationTests
{
    /// <summary>
    /// Проверяет частичное резервирование, выделение без изменения счётчиков и идемпотентное освобождение.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки остатков и единственных фактов операций.</returns>
    [Fact]
    public async Task ReservationLifecyclePreservesCountersAndIgnoresDuplicatesAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await CreateServicesAsync(postgres.GetConnectionString());
        var factory = services.GetRequiredService<IInventoryUnitOfWorkFactory>();
        var available = Guid.NewGuid();
        var insufficient = Guid.NewGuid();
        var missing = Guid.NewGuid();

        await SeedStockAsync(factory, available, 5);
        await SeedStockAsync(factory, insufficient, 2);

        var command = new ReserveInventoryLinesCommand(Guid.NewGuid(),
        [
            new ReservationLineRequest(missing, 1),
            new ReservationLineRequest(insufficient, 3),
            new ReservationLineRequest(available, 3)
        ]);
        var reserve = services.GetRequiredService<ReserveInventoryLinesCommandHandler>();

        await using (var unit = await factory.BeginAsync())
        {
            Assert.True((await reserve.HandleAsync(command, unit)).IsSuccess);
            await unit.CommitAsync();
        }

        await using (var unit = await factory.BeginAsync())
        {
            Assert.True((await reserve.HandleAsync(command, unit)).IsSuccess);
            var reservation = (await unit.Reservations.GetByOrderIdAsync(command.OrderId))!;
            Assert.Equal(ReservationStatus.Active, reservation.Status);
            Assert.Equal(new InventoryTestClock().GetUtcNow().AddMinutes(15), reservation.ExpiresAt);
            Assert.Equal(1, reservation.Lines.Count(line => line.Status == ReservationLineStatus.Confirmed));
            Assert.Equal(2, reservation.Lines.Count(line => line.Status == ReservationLineStatus.Unavailable));
            Assert.Equal(3, (await unit.Inventory.GetByProductIdAsync(available))!.Reserved);
            Assert.Equal(0, (await unit.Inventory.GetByProductIdAsync(insufficient))!.Reserved);
            await unit.CommitAsync();
        }

        var allocate = services.GetRequiredService<AllocateInventoryReservationCommandHandler>();
        var allocateCommand = new AllocateInventoryReservationCommand(command.OrderId);

        await using (var unit = await factory.BeginAsync())
        {
            Assert.True((await allocate.HandleAsync(allocateCommand, unit)).IsSuccess);
            Assert.True((await allocate.HandleAsync(allocateCommand, unit)).IsSuccess);
            Assert.Equal(3, (await unit.Inventory.GetByProductIdAsync(available))!.Reserved);
            Assert.Equal(ReservationStatus.Allocated, (await unit.Reservations.GetByOrderIdAsync(command.OrderId))!.Status);
            Assert.Empty(await unit.Reservations.ClaimExpiredAsync(new InventoryTestClock().GetUtcNow().AddDays(1), 10));
            await unit.CommitAsync();
        }

        var release = services.GetRequiredService<ReleaseInventoryReservationCommandHandler>();
        var releaseCommand = new ReleaseInventoryReservationCommand(command.OrderId, ReservationReleaseReason.Manual);

        await using (var unit = await factory.BeginAsync())
        {
            Assert.True((await release.HandleAsync(releaseCommand, unit)).IsSuccess);
            Assert.True((await release.HandleAsync(releaseCommand, unit)).IsSuccess);
            Assert.Equal(0, (await unit.Inventory.GetByProductIdAsync(available))!.Reserved);
            Assert.Equal(5, (await unit.Inventory.GetByProductIdAsync(available))!.Quantity);
            Assert.Equal(ReservationStatus.Released, (await unit.Reservations.GetByOrderIdAsync(command.OrderId))!.Status);
            await unit.CommitAsync();
        }

        var messages = await ReadOutboxAsync(postgres.GetConnectionString());
        Assert.Single(messages, message => message.EventType == "inventory.reserved.v1");
        Assert.Single(messages, message => message.EventType == "inventory.allocated.v1");
        Assert.Single(messages, message => message.EventType == "inventory.released.v1");
    }

    /// <summary>
    /// Проверяет компенсацию проигравшей вставки после того, как обе команды увидели отсутствие резерва.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается без удвоения reserved и события резервирования.</returns>
    [Fact]
    public async Task CompetingCommandsForSameOrderDoNotDoubleReserveAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await CreateServicesAsync(postgres.GetConnectionString());
        var factory = services.GetRequiredService<IInventoryUnitOfWorkFactory>();
        var product = Guid.NewGuid();
        await SeedStockAsync(factory, product, 10);

        var command = new ReserveInventoryLinesCommand(Guid.NewGuid(), [new ReservationLineRequest(product, 3)]);
        var handler = services.GetRequiredService<ReserveInventoryLinesCommandHandler>();
        var barrier = new ReservationReadBarrier();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        await Task.WhenAll(
            ReserveAndCommitAsync(factory, handler, command, barrier, deadline.Token),
            ReserveAndCommitAsync(factory, handler, command, barrier, deadline.Token));

        await using var verification = await factory.BeginAsync();
        Assert.Equal(3, (await verification.Inventory.GetByProductIdAsync(product))!.Reserved);
        Assert.Single((await verification.Reservations.GetByOrderIdAsync(command.OrderId))!.Lines);

        var messages = await ReadOutboxAsync(postgres.GetConnectionString());
        Assert.Single(messages, message => message.EventType == "inventory.reserved.v1");
    }

    /// <summary>
    /// Проверяет откат складского счётчика, резерва и уже записанного outbox после отказа.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается успешным повтором той же команды после отката.</returns>
    [Fact]
    public async Task FailureAfterReservationOutboxRollsBackWholeTransactionAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        var failure = new OutboxAppendFailureProbe { FailNext = false };
        await using var services = await CreateServicesAsync(postgres.GetConnectionString(), registrations =>
        {
            registrations.AddScoped<ITransactionalEventOutbox>(provider => new FailAfterOutboxAppend(
                provider.GetRequiredService<PostgresTransactionalEventOutbox<InventoryDbContext>>(), failure));
        });
        var factory = services.GetRequiredService<IInventoryUnitOfWorkFactory>();
        var product = Guid.NewGuid();
        await SeedStockAsync(factory, product, 5);

        failure.FailNext = true;
        var command = new ReserveInventoryLinesCommand(Guid.NewGuid(), [new ReservationLineRequest(product, 3)]);
        var handler = services.GetRequiredService<ReserveInventoryLinesCommandHandler>();

        await using (var abandoned = await factory.BeginAsync())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(command, abandoned));
        }

        await using (var verification = await factory.BeginAsync())
        {
            Assert.Equal(0, (await verification.Inventory.GetByProductIdAsync(product))!.Reserved);
            Assert.Null(await verification.Reservations.GetByOrderIdAsync(command.OrderId));
        }

        await using (var retry = await factory.BeginAsync())
        {
            Assert.True((await handler.HandleAsync(command, retry)).IsSuccess);
            await retry.CommitAsync();
        }

        var messages = await ReadOutboxAsync(postgres.GetConnectionString());
        Assert.Single(messages, message => message.EventType == "inventory.reserved.v1");
    }

    /// <summary>
    /// Проверяет административную корректировку, отсутствие товара и запрет уменьшения ниже занятого количества.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки сохранённого результата и бизнес-отказов.</returns>
    [Fact]
    public async Task AdjustmentUsesAdminActorAndPreservesReservedStockAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await CreateServicesAsync(postgres.GetConnectionString());
        var factory = services.GetRequiredService<IInventoryUnitOfWorkFactory>();
        var product = Guid.NewGuid();
        await SeedStockAsync(factory, product, 5);

        var handler = services.GetRequiredService<AdjustInventoryStockCommandHandler>();
        var admin = new Actor(Guid.NewGuid(), ActorRole.Admin);
        var forbidden = await handler.HandleAsync(new AdjustInventoryStockCommand(admin with
        {
            Role = ActorRole.User
        }, product, 10, "Delivery"));
        Assert.Equal("FORBIDDEN", forbidden.Error.Code);
        var missing = await handler.HandleAsync(new AdjustInventoryStockCommand(admin, Guid.NewGuid(), 1, "Delivery"));
        Assert.Equal("inventory_not_found", missing.Error.Code);
        var adjusted = await handler.HandleAsync(new AdjustInventoryStockCommand(admin, product, 2, "Delivery"));
        Assert.True(adjusted.IsSuccess);
        Assert.Equal(7, adjusted.Value.Quantity);

        await using (var unit = await factory.BeginAsync())
        {
            Assert.True((await unit.Inventory.ReserveAsync(product, 6))!.Value.IsSuccess);
            await unit.CommitAsync();
        }

        var invalid = await handler.HandleAsync(new AdjustInventoryStockCommand(admin, product, -2, "Correction"));
        Assert.Equal("negative_stock_adjustment", invalid.Error.Code);

        await using var verification = await factory.BeginAsync();
        Assert.Equal(7, (await verification.Inventory.GetByProductIdAsync(product))!.Quantity);
        Assert.Equal(6, (await verification.Inventory.GetByProductIdAsync(product))!.Reserved);
    }

    /// <summary>
    /// Проверяет владение внешней транзакцией и сохранение её работоспособности после освобождения DI-области.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается фиксацией изменений внешним владельцем.</returns>
    [Fact]
    public async Task AttachedScopeCannotCommitOrDisposeCallerTransactionAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await CreateServicesAsync(postgres.GetConnectionString());
        var scopes = services.GetRequiredService<PostgresInventoryUnitOfWorkFactory>();
        var factory = services.GetRequiredService<IInventoryUnitOfWorkFactory>();
        var product = Guid.NewGuid();

        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await using var connection = await source.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await using (var attached = await scopes.AttachAsync(connection, transaction, actorId: "external-actor"))
        {
            await attached.Inventory.CreateZeroAsync(product);
            Assert.True((await attached.Inventory.AdjustAsync(product, 3, "External transaction"))!.Value.IsSuccess);
            await Assert.ThrowsAsync<InvalidOperationException>(() => attached.CommitAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => attached.RollbackAsync());
        }

        Assert.Equal(System.Data.ConnectionState.Open, connection.State);
        await transaction.CommitAsync();

        await using var verification = await factory.BeginAsync();
        Assert.Equal(3, (await verification.Inventory.GetByProductIdAsync(product))!.Quantity);
    }

    /// <summary>
    /// Проверяет отказ некорректной команды до изменения остатка и TTL-конфигурации до выполнения обработчика.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки предохранителей прикладного слоя.</returns>
    [Fact]
    public async Task InvalidReservationInputDoesNotChangeStockAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await CreateServicesAsync(postgres.GetConnectionString());
        var factory = services.GetRequiredService<IInventoryUnitOfWorkFactory>();
        var product = Guid.NewGuid();
        await SeedStockAsync(factory, product, 5);
        var handler = services.GetRequiredService<ReserveInventoryLinesCommandHandler>();
        var command = new ReserveInventoryLinesCommand(Guid.NewGuid(),
        [
            new ReservationLineRequest(product, 2),
            new ReservationLineRequest(Guid.NewGuid(), 0)
        ]);

        await using (var unit = await factory.BeginAsync())
        {
            var result = await handler.HandleAsync(command, unit);
            Assert.True(result.IsFailure);
            Assert.Equal(0, (await unit.Inventory.GetByProductIdAsync(product))!.Reserved);
            await unit.CommitAsync();
        }

        var registrations = new ServiceCollection();
        registrations.AddInventoryApplication(options => options.TimeToLiveMinutes = 0);
        await using var invalidOptions = registrations.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() => invalidOptions.GetRequiredService<ReserveInventoryLinesCommandHandler>());
    }

    /// <summary>
    /// Проверяет общий сценарий освобождения для TTL-sweep и единственный факт с причиной expired.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после снятия просроченного резерва.</returns>
    [Fact]
    public async Task ExpiredReservationUsesSharedReleaseScenarioAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await CreateServicesAsync(postgres.GetConnectionString());
        var factory = services.GetRequiredService<IInventoryUnitOfWorkFactory>();
        var product = Guid.NewGuid();
        await SeedStockAsync(factory, product, 5);

        var command = new ReserveInventoryLinesCommand(Guid.NewGuid(), [new ReservationLineRequest(product, 2)]);
        var reserve = services.GetRequiredService<ReserveInventoryLinesCommandHandler>();

        await using (var unit = await factory.BeginAsync())
        {
            Assert.True((await reserve.HandleAsync(command, unit)).IsSuccess);
            await unit.CommitAsync();
        }

        var release = services.GetRequiredService<ReleaseInventoryReservationCommandHandler>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow().AddMinutes(16);

        await using (var unit = await factory.BeginAsync())
        {
            var expired = Assert.Single(await unit.Reservations.ClaimExpiredAsync(now, 10));
            var releaseCommand = new ReleaseInventoryReservationCommand(expired.OrderId, ReservationReleaseReason.Expired);
            Assert.True((await release.HandleAsync(releaseCommand, unit)).IsSuccess);
            Assert.Empty(await unit.Reservations.ClaimExpiredAsync(now, 10));
            Assert.Equal(0, (await unit.Inventory.GetByProductIdAsync(product))!.Reserved);
            Assert.Equal(ReservationStatus.Expired, (await unit.Reservations.GetByOrderIdAsync(command.OrderId))!.Status);
            await unit.CommitAsync();
        }

        var messages = await ReadOutboxAsync(postgres.GetConnectionString());
        var released = Assert.Single(messages, message => message.EventType == "inventory.released.v1");
        var reason = Assert.IsType<System.Text.Json.JsonElement>(released.Payload["reason"]);
        Assert.Equal("expired", reason.GetString());
    }

    private async Task ReserveAndCommitAsync(
        IInventoryUnitOfWorkFactory factory,
        ReserveInventoryLinesCommandHandler handler,
        ReserveInventoryLinesCommand command,
        ReservationReadBarrier barrier,
        CancellationToken cancellationToken)
    {
        await using var transaction = await factory.BeginAsync(cancellationToken);
        var synchronized = new BarrierInventoryUnitOfWork(transaction, barrier);
        var result = await handler.HandleAsync(command, synchronized, cancellationToken);
        Assert.True(result.IsSuccess);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task SeedStockAsync(IInventoryUnitOfWorkFactory factory, Guid productId, int quantity)
    {
        await using var unit = await factory.BeginAsync();
        Assert.True(await unit.Inventory.CreateZeroAsync(productId));
        Assert.True((await unit.Inventory.AdjustAsync(productId, quantity, "Initial stock"))!.Value.IsSuccess);
        await unit.CommitAsync();
    }

    private async Task<IReadOnlyList<OutboxMessage>> ReadOutboxAsync(string connectionString)
    {
        await using var source = NpgsqlDataSource.Create(connectionString);
        await using var transaction = await new PostgresOutboxFactory(source).BeginAsync(default);
        return await transaction.ClaimUnpublishedAsync(100, DateTimeOffset.UtcNow, default);
    }

    private async Task<ServiceProvider> CreateServicesAsync(string connectionString, Action<IServiceCollection>? configure = null)
    {
        var registrations = new ServiceCollection();
        registrations.AddSingleton<TimeProvider, InventoryTestClock>();
        registrations.AddInventoryInfrastructure(connectionString);
        registrations.AddInventoryApplication();
        configure?.Invoke(registrations);

        var services = registrations.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        await context.Database.EnsureCreatedAsync();

        return services;
    }
}
