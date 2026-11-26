using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using CSharpFunctionalExtensions;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Inventory.Application.Abstractions;
using ProductsFlow.Inventory.Application.Decorators;
using ProductsFlow.Inventory.Application.Projections;
using ProductsFlow.Inventory.Application.Queries;
using ProductsFlow.Inventory.Application.Reservations.Expire;
using ProductsFlow.Inventory.Application.Stock;
using ProductsFlow.Inventory.Application.Stock.AdjustStock;
using ProductsFlow.Inventory.Application.Stock.CreateZero;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.Repositories;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using InventoryAggregate = ProductsFlow.Inventory.Domain.Aggregates.Inventory;

namespace ProductsFlow.Inventory.Application.Tests;

/// <summary>
/// Комплексные тесты CQRS-слоя <c>ProductsFlow.Inventory.Application</c>:
/// 3-слойный конвейер <c>Scrutor</c> (<c>Logging → Metrics → Validation → Handler</c>),
/// <c>Singleton</c>-валидаторы <c>FluentValidation</c> (<c>MustBeValueObject</c>),
/// все 7 сценариев (Write, TTL-Sweep, Read Queries, Read-Model Projections).
/// </summary>
public sealed class InventoryCqrsPipelineTests
{
    private static readonly DateTimeOffset FixedUtcNow = DateTimeOffset.Parse("2026-03-15T12:00:00Z");

    /// <summary>
    /// Проверяет, что все 7 валидаторов <c>FluentValidation</c> зарегистрированы через <c>Scrutor</c> строго как <c>Singleton</c>.
    /// </summary>
    [Fact]
    public void AllSevenFluentValidatorsAreRegisteredAsSingletons()
    {
        var services = new ServiceCollection();
        var harness = new InMemoryInventoryHarness();
        RegisterHarness(services, harness);
        services.AddInventoryAllUseCases();

        var validatorDescriptors = services
            .Where(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IValidator<>))
            .ToArray();

        Assert.Equal(7, validatorDescriptors.Length);
        Assert.All(validatorDescriptors, descriptor => Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime));
    }

    /// <summary>
    /// Проверяет, что декоратор валидации прерывает некорректную команду до обращения к БД,
    /// а декоратор метрик записывает теги <c>handler</c>, <c>kind</c>, <c>outcome</c> и <c>error_type</c>.
    /// </summary>
    /// <returns>Задача проверки конвейера декораторов.</returns>
    [Fact]
    public async Task ScrutorPipelineValidatesBeforeDatabaseAndRecordsMetricsAsync()
    {
        var harness = new InMemoryInventoryHarness();
        var services = new ServiceCollection();
        RegisterHarness(services, harness);
        services.AddInventoryAllUseCases();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        var recorded = new ConcurrentBag<(string Handler, string Outcome)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == InventoryApplicationMetrics.MeterName && instrument.Name == "inventory.cqrs.requests")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            string? handler = null;
            string? outcome = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "handler") handler = tag.Value?.ToString();
                if (tag.Key == "outcome") outcome = tag.Value?.ToString();
            }

            if (handler is not null && outcome is not null)
            {
                recorded.Add((handler, outcome));
            }
        });
        listener.Start();

        var adjustHandler = provider.GetRequiredService<ICommandHandler<AdjustInventoryStockCommand, InventoryView>>();

        // 1. Пустой ProductId и пустая причина -> отказ в ValidationCommandHandlerDecorator, UoW не открывается!
        var invalid = await adjustHandler.Handle(
            new AdjustInventoryStockCommand(new Actor(Guid.NewGuid(), ActorRole.Admin), Guid.Empty, 5, "   "),
            CancellationToken.None);
        Assert.True(invalid.IsFailure);
        Assert.Equal(0, harness.BeginCount);
        Assert.Contains(recorded, x => x.Handler == nameof(AdjustInventoryStockCommand) && x.Outcome == "failure");

        // 2. Обычный пользователь -> 403 Forbidden.
        var productId = Guid.NewGuid();
        var createHandler = provider.GetRequiredService<ICommandHandler<CreateZeroInventoryCommand, InventoryView>>();
        var created = await createHandler.Handle(new CreateZeroInventoryCommand(productId), CancellationToken.None);
        Assert.True(created.IsSuccess);
        Assert.Equal(0, created.Value.Quantity);

        var forbidden = await adjustHandler.Handle(
            new AdjustInventoryStockCommand(new Actor(Guid.NewGuid(), ActorRole.User), productId, 10, "delivery"),
            CancellationToken.None);
        Assert.True(forbidden.IsFailure);
        Assert.Equal(ErrorType.Forbidden, forbidden.Error.Type);

        // 3. Администратор -> успешная корректировка с trim причины и метрикой success.
        var adjusted = await adjustHandler.Handle(
            new AdjustInventoryStockCommand(new Actor(Guid.NewGuid(), ActorRole.Admin), productId, 10, "  delivery  "),
            CancellationToken.None);
        Assert.True(adjusted.IsSuccess);
        Assert.Equal(10, adjusted.Value.Quantity);
        Assert.Equal("delivery", harness.LastAdjustmentReason);
        Assert.Contains(recorded, x => x.Handler == nameof(AdjustInventoryStockCommand) && x.Outcome == "success");
    }

    /// <summary>
    /// Проверяет пакетный CQRS-сценарий TTL-очистки <see cref="ExpireReservationsCommand"/>:
    /// освобождение подтверждённых строк в каноническом порядке <c>ProductId</c> и валидацию <c>BatchLimit</c>.
    /// </summary>
    /// <returns>Задача проверки TTL-sweep сценария.</returns>
    [Fact]
    public async Task ExpireReservationsCommandReleasesConfirmedLinesInCanonicalOrderAsync()
    {
        var harness = new InMemoryInventoryHarness();
        var productB = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
        var productA = Guid.Parse("00000000-0000-0000-0000-000000000001");

        var stockA = InventoryAggregate.Reconstitute(new(productA, 10, 4));
        var stockB = InventoryAggregate.Reconstitute(new(productB, 10, 2));
        harness.Stocks[productA] = stockA;
        harness.Stocks[productB] = stockB;

        var expiredReservation = Reservation.Create(
            Guid.NewGuid(),
            [
                ReservationLine.Create(Guid.NewGuid(), productB, 2, ReservationLineStatus.Confirmed).Value,
                ReservationLine.Create(Guid.NewGuid(), Guid.NewGuid(), 1, ReservationLineStatus.Unavailable).Value,
                ReservationLine.Create(Guid.NewGuid(), productA, 4, ReservationLineStatus.Confirmed).Value
            ],
            15,
            FixedUtcNow.AddMinutes(-20));
        harness.Reservations[expiredReservation.OrderId] = expiredReservation;

        var services = new ServiceCollection();
        RegisterHarness(services, harness);
        services.AddInventoryUseCases();

        using var provider = services.BuildServiceProvider();
        var handler = provider.GetRequiredService<ICommandHandler<ExpireReservationsCommand, ExpireReservationsResult>>();

        var badLimit = await handler.Handle(new ExpireReservationsCommand(0), CancellationToken.None);
        Assert.True(badLimit.IsFailure);
        Assert.Equal("invalid_batch_limit", badLimit.Error.Code);

        var result = await handler.Handle(new ExpireReservationsCommand(25), CancellationToken.None);
        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.ExpiredCount);
        Assert.Equal(2, result.Value.ReleasedLinesCount);
        Assert.Equal([productA, productB], harness.ReleasedOrder);
        Assert.Equal(0, harness.Stocks[productA].Reserved);
        Assert.Equal(0, harness.Stocks[productB].Reserved);
        Assert.Equal(ReservationStatus.Expired, harness.Reservations[expiredReservation.OrderId].Status);
    }

    /// <summary>
    /// Проверяет CQRS-проекции и запросы чтения MongoDB Read-Model БД (<see cref="ProjectInventoryStockCommand"/>,
    /// <see cref="GetInventoryStockQuery"/>, <see cref="ProjectInventoryReservationCommand"/>, <see cref="GetReservationByOrderQuery"/>).
    /// </summary>
    /// <returns>Задача проверки read-side и projection сценариев.</returns>
    [Fact]
    public async Task ReadModelProjectionsAndQueriesWorkWithoutWriteDatabaseAsync()
    {
        var harness = new InMemoryInventoryHarness();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FixedTimeProvider(FixedUtcNow));
        services.AddSingleton<IInventoryReadModelReader>(harness);
        services.AddSingleton<IInventoryReadModelProjector>(harness);
        services.AddInventoryReadQueries();
        services.AddInventoryReadModelProjections();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        var productId = Guid.NewGuid();
        var projectStock = provider.GetRequiredService<ICommandHandler<ProjectInventoryStockCommand>>();
        var getStock = provider.GetRequiredService<IQueryHandler<GetInventoryStockQuery, InventoryStockReadView>>();

        var invalidProjection = await projectStock.Handle(
            new ProjectInventoryStockCommand(productId, Quantity: 3, Reserved: 5, ProjectionVersion: 1, FixedUtcNow),
            CancellationToken.None);
        Assert.True(invalidProjection.IsFailure);
        Assert.Equal("invalid_stock_projection", invalidProjection.Error.Code);

        Assert.True((await projectStock.Handle(
            new ProjectInventoryStockCommand(productId, Quantity: 10, Reserved: 3, ProjectionVersion: 1, FixedUtcNow),
            CancellationToken.None)).IsSuccess);

        var stockView = await getStock.Handle(new GetInventoryStockQuery(productId), CancellationToken.None);
        Assert.True(stockView.IsSuccess);
        Assert.Equal(7, stockView.Value.Available);

        var orderId = Guid.NewGuid();
        var projectRes = provider.GetRequiredService<ICommandHandler<ProjectInventoryReservationCommand>>();
        var getRes = provider.GetRequiredService<IQueryHandler<GetReservationByOrderQuery, InventoryReservationReadView>>();

        Assert.True((await projectRes.Handle(
            new ProjectInventoryReservationCommand(
                orderId,
                "active",
                FixedUtcNow.AddMinutes(15),
                [new InventoryReservationLineReadView(productId, 3, "confirmed")],
                1,
                FixedUtcNow),
            CancellationToken.None)).IsSuccess);

        var resView = await getRes.Handle(new GetReservationByOrderQuery(orderId), CancellationToken.None);
        Assert.True(resView.IsSuccess);
        Assert.Single(resView.Value.Lines);
        Assert.Equal("active", resView.Value.Status);
    }

    private static void RegisterHarness(IServiceCollection services, InMemoryInventoryHarness harness)
    {
        services.AddSingleton<TimeProvider>(new FixedTimeProvider(FixedUtcNow));
        services.AddSingleton<IInventoryUnitOfWorkFactory>(harness);
        services.AddSingleton<IInventoryReadModelReader>(harness);
        services.AddSingleton<IInventoryReadModelProjector>(harness);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class InMemoryInventoryHarness
        : IInventoryUnitOfWorkFactory, IInventoryReadModelReader, IInventoryReadModelProjector
    {
        public int BeginCount { get; private set; }
        public string? LastAdjustmentReason { get; set; }
        public Dictionary<Guid, InventoryAggregate> Stocks { get; } = [];
        public Dictionary<Guid, Reservation> Reservations { get; } = [];
        public List<Guid> ReleasedOrder { get; } = [];
        public Dictionary<Guid, InventoryStockReadView> StockViews { get; } = [];
        public Dictionary<Guid, InventoryReservationReadView> ReservationViews { get; } = [];

        public Task<IInventoryUnitOfWork> BeginAsync(
            CancellationToken cancellationToken = default,
            string? actorId = null,
            string? traceContext = null)
        {
            BeginCount++;
            return Task.FromResult<IInventoryUnitOfWork>(new Unit(this));
        }

        public Task<InventoryStockReadView?> GetStockByProductIdAsync(Guid productId, CancellationToken cancellationToken = default) =>
            Task.FromResult(StockViews.TryGetValue(productId, out var view) ? view : null);

        public Task<InventoryReservationReadView?> GetReservationByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult(ReservationViews.TryGetValue(orderId, out var view) ? view : null);

        public Task UpsertStockAsync(InventoryStockReadView view, CancellationToken cancellationToken = default)
        {
            StockViews[view.ProductId] = view;
            return Task.CompletedTask;
        }

        public Task UpsertReservationAsync(InventoryReservationReadView view, CancellationToken cancellationToken = default)
        {
            ReservationViews[view.OrderId] = view;
            return Task.CompletedTask;
        }

        private sealed class Unit(InMemoryInventoryHarness owner) : IInventoryUnitOfWork
        {
            public IInventoryRepository Inventory { get; } = new StockRepo(owner);
            public IReservationRepository Reservations { get; } = new ResRepo(owner);
            public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class StockRepo(InMemoryInventoryHarness owner) : IInventoryRepository
        {
            public Task<InventoryAggregate?> GetByProductIdAsync(Guid productId, CancellationToken cancellationToken = default) =>
                Task.FromResult(owner.Stocks.TryGetValue(productId, out var stock) ? stock : null);

            public Task<bool> CreateZeroAsync(Guid productId, CancellationToken cancellationToken = default)
            {
                if (owner.Stocks.ContainsKey(productId)) return Task.FromResult(false);
                owner.Stocks[productId] = InventoryAggregate.CreateZero(productId);
                return Task.FromResult(true);
            }

            public Task<Result<InventoryAggregate, DomainError>?> AdjustAsync(
                Guid productId, int delta, string reason, CancellationToken cancellationToken = default)
            {
                if (!owner.Stocks.TryGetValue(productId, out var stock))
                {
                    return Task.FromResult<Result<InventoryAggregate, DomainError>?>(null);
                }

                owner.LastAdjustmentReason = reason;
                var res = stock.Adjust(delta, FixedUtcNow);
                return Task.FromResult<Result<InventoryAggregate, DomainError>?>(
                    res.IsSuccess
                        ? Result.Success<InventoryAggregate, DomainError>(stock)
                        : Result.Failure<InventoryAggregate, DomainError>(res.Error));
            }

            public Task<Result<InventoryAggregate, DomainError>?> ReserveAsync(
                Guid productId, int quantity, CancellationToken cancellationToken = default)
            {
                if (!owner.Stocks.TryGetValue(productId, out var stock))
                {
                    return Task.FromResult<Result<InventoryAggregate, DomainError>?>(null);
                }

                var res = stock.Reserve(quantity);
                return Task.FromResult<Result<InventoryAggregate, DomainError>?>(
                    res.IsSuccess
                        ? Result.Success<InventoryAggregate, DomainError>(stock)
                        : Result.Failure<InventoryAggregate, DomainError>(res.Error));
            }

            public Task<Result<InventoryAggregate, DomainError>?> ReleaseAsync(
                Guid productId, int quantity, CancellationToken cancellationToken = default)
            {
                if (!owner.Stocks.TryGetValue(productId, out var stock))
                {
                    return Task.FromResult<Result<InventoryAggregate, DomainError>?>(null);
                }

                owner.ReleasedOrder.Add(productId);
                var res = stock.Release(quantity);
                return Task.FromResult<Result<InventoryAggregate, DomainError>?>(
                    res.IsSuccess
                        ? Result.Success<InventoryAggregate, DomainError>(stock)
                        : Result.Failure<InventoryAggregate, DomainError>(res.Error));
            }
        }

        private sealed class ResRepo(InMemoryInventoryHarness owner) : IReservationRepository
        {
            public Task<Reservation?> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
                Task.FromResult(owner.Reservations.TryGetValue(orderId, out var r) ? r : null);

            public Task<bool> TryCreateAsync(Reservation reservation, CancellationToken cancellationToken = default)
            {
                if (owner.Reservations.ContainsKey(reservation.OrderId)) return Task.FromResult(false);
                owner.Reservations[reservation.OrderId] = reservation;
                return Task.FromResult(true);
            }

            public Task<IReadOnlyList<Reservation>> ClaimExpiredAsync(
                DateTimeOffset now, int limit, CancellationToken cancellationToken = default)
            {
                IReadOnlyList<Reservation> expired = owner.Reservations.Values
                    .Where(r => r.IsExpiredAt(now))
                    .Take(limit)
                    .ToArray();
                return Task.FromResult(expired);
            }

            public Task SaveAsync(Reservation reservation, CancellationToken cancellationToken = default)
            {
                owner.Reservations[reservation.OrderId] = reservation;
                return Task.CompletedTask;
            }
        }
    }
}
