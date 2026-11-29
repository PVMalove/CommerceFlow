using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Authorization;
using ProductsFlow.Order.Application.Orders.Queries;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.Aggregates;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.Snapshots;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;
using ProductsFlow.Order.Persistence.Postgres;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Infrastructure.Tests;

/// <summary>
/// Тесты Highload P3 для Order: маршрутизация read-only запросов на PostgreSQL read-replica
/// (<see cref="OrderReadOnlyDataSource"/>) и чтение заказа через <see cref="IOrderReadStore"/> без write-транзакции.
/// </summary>
public sealed class OrderHighloadP3Tests
{
    /// <summary>
    /// Проверяет, что <see cref="OrderPostgresOptions"/> и <see cref="OrderReadOnlyDataSource"/>
    /// создают отдельный пул при заданной <c>ReadOnlyConnectionString</c> и безопасно откатываются на primary при её отсутствии.
    /// </summary>
    [Fact]
    public void OrderReadReplicaDataSourceUsesDedicatedPoolWhenConfiguredAndFallsBackToPrimary()
    {
        var replicaConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OrderPostgres:ConnectionString"] = "Host=pg-primary;Database=orders;Username=app",
                ["OrderPostgres:ReadOnlyConnectionString"] = "Host=pg-replica;Database=orders;Username=app"
            })
            .Build();
        var replicaServices = new ServiceCollection();
        replicaServices.AddOrderPostgresPersistence(replicaConfig);
        using var replicaProvider = replicaServices.BuildServiceProvider();
        Assert.True(replicaProvider.GetRequiredService<OrderReadOnlyDataSource>().UsesDedicatedReplica);

        var primaryConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OrderPostgres:ConnectionString"] = "Host=pg-primary;Database=orders;Username=app"
            })
            .Build();
        var primaryServices = new ServiceCollection();
        primaryServices.AddOrderPostgresPersistence(primaryConfig);
        using var primaryProvider = primaryServices.BuildServiceProvider();
        Assert.False(primaryProvider.GetRequiredService<OrderReadOnlyDataSource>().UsesDedicatedReplica);
    }

    /// <summary>
    /// Проверяет, что <see cref="GetOrderQueryHandler"/> при наличии <see cref="IOrderReadStore"/>
    /// читает заказ без открытия write-транзакции через <see cref="ICheckoutUnitOfWorkFactory"/>.
    /// </summary>
    [Fact]
    public async Task GetOrderQueryHandlerUsesReadStoreWithoutOpeningWriteTransaction()
    {
        var ownerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var line = OrderLine.CreateFromKopecks(Guid.NewGuid(), Guid.NewGuid(), 2, 15000).Value;
        var aggregate = OrderAggregate.Reconstitute(new OrderState(
            OrderId.Create(orderId).Value,
            CustomerId.Create(ownerId).Value,
            OrderStatus.Pending,
            SagaStep.AwaitingReservation,
            [line],
            FailureReason: null,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            PaymentAuthorizationId: null));

        var readStore = new StubOrderReadStore(aggregate);
        var writeFactory = new ThrowingWriteUnitOfWorkFactory();
        var handler = new GetOrderQueryHandler(
            writeFactory,
            new OrderAuthorizer(),
            new OrderViewMapper(),
            readStore);

        var result = await handler.Handle(
            new GetOrderQuery(new Actor(ownerId, ActorRole.User), orderId),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(orderId, result.Value.Id);
        Assert.Equal(1, readStore.Calls);
    }

    private sealed class StubOrderReadStore(OrderAggregate order) : IOrderReadStore
    {
        public int Calls { get; private set; }

        public Task<OrderAggregate?> GetByIdAsync(Guid orderId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<OrderAggregate?>(orderId == order.Id.Value ? order : null);
        }
    }

    private sealed class ThrowingWriteUnitOfWorkFactory : ICheckoutUnitOfWorkFactory
    {
        public Task<ICheckoutUnitOfWork> BeginAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Write UoW must not be opened when IOrderReadStore is available.");
    }
}
