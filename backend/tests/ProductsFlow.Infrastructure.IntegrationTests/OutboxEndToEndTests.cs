using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Infrastructure;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.RabbitMq;
using ProductsFlow.Messaging.RabbitMq.Events;
using ProductsFlow.Messaging.RabbitMq.Outbox;
using ProductsFlow.Persistence.Postgres.Outbox;
using ProductsFlow.TestSupport.Containers;
using RabbitMQ.Client;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверяет общий издатель outbox на EF-схеме Catalog без ручного SQL.
/// </summary>
public class OutboxEndToEndTests
{
    /// <summary>
    /// Проверяет фиксацию подтверждённого события и отложенный повтор события без маршрута в одном пакете.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки подтверждения и срока повтора.</returns>
    [Fact]
    public async Task ConfirmedEventIsMarkedPublishedAndUnroutableEventIsRetriedAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var postgres = TestInfrastructure.PostgreSql();
        await using var rabbit = TestInfrastructure.RabbitMq();
        await Task.WhenAll(postgres.StartAsync(deadline.Token), rabbit.StartAsync(deadline.Token));
        var registrations = new ServiceCollection();
        registrations.AddCatalogInfrastructure(postgres.GetConnectionString()).AddRabbitMqEventConsumers().AddRabbitMqOutboxTransport();
        registrations.AddSingleton(_ => NpgsqlDataSource.Create(postgres.GetConnectionString()));
        registrations.AddSingleton<IOutboxTransactionFactory, PostgresOutboxFactory>();
        await using var services = registrations.BuildServiceProvider();
        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.MigrateAsync(deadline.Token);
        }

        var units = services.GetRequiredService<ICatalogUnitOfWorkFactory>();
        Guid first;
        Guid second;
        var now = DateTimeOffset.UtcNow;
        await using (var unit = await units.BeginAsync(cancellationToken: deadline.Token))
        {
            var routed = Product.Create(Guid.NewGuid(), "Routed", "Description", 1m, "Books", Guid.NewGuid(), now).Value;
            var unrouted = Product.Create(Guid.NewGuid(), "Unrouted", "Description", 1m, "Books", Guid.NewGuid(), now).Value;
            Assert.True((await unit.Products.AddAsync(routed, deadline.Token)).IsSuccess);
            Assert.True((await unit.Products.AddAsync(unrouted, deadline.Token)).IsSuccess);
            first = routed.Id.Value;
            second = unrouted.Id.Value;
            await unit.CommitAsync(deadline.Token);
        }

        await using var probe = new CatalogOutboxProbeContext(new DbContextOptionsBuilder<CatalogOutboxProbeContext>().UseNpgsql(postgres.GetConnectionString()).Options);
        await probe.Events.Where(row => row.AggregateId == second).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.EventType, "no.route.v1"), deadline.Token);
        var factory = new ConnectionFactory { Uri = new Uri(rabbit.GetConnectionString()) };
        await using var connection = await factory.CreateConnectionAsync(deadline.Token);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: deadline.Token);
        var queue = await services.GetRequiredService<RabbitMqEventConsumerFactory>().DeclareAsync(
            connection,
            "consumer",
            "consumer.products",
            ["product.created.v2"],
            ProductsFlow.Kernel.Platform.Messaging.Topology.DefaultRetryStages,
            deadline.Token);
        await using var transport = await services.GetRequiredService<RabbitMqOutboxTransportFactory>().CreateAsync(connection, deadline.Token);
        var publisher = ActivatorUtilities.CreateInstance<OutboxPublisher>(services, transport);
        await publisher.RunOnceAsync(deadline.Token);
        var rows = await probe.Events.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(deadline.Token);
        Assert.Equal(2, rows.Length);
        Assert.Equal(first, rows[0].AggregateId);
        Assert.NotNull(rows[0].PublishedAt);
        Assert.Equal(0, rows[0].Attempts);
        Assert.Equal(second, rows[1].AggregateId);
        Assert.Null(rows[1].PublishedAt);
        Assert.Equal(1, rows[1].Attempts);
        Assert.NotNull(rows[1].NextAttemptAt);
        var delivered = await channel.BasicGetAsync(queue, autoAck: false, deadline.Token);
        Assert.NotNull(delivered);
        Assert.Equal(rows[0].Id.ToString(System.Globalization.CultureInfo.InvariantCulture), delivered.BasicProperties.MessageId);
        await channel.BasicAckAsync(delivered.DeliveryTag, multiple: false, deadline.Token);
    }
}
