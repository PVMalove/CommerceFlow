using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Catalog.Infrastructure;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Kernel.Platform.EventSourcing;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверяет конкурентный append и откат пакетов event store на настоящем PostgreSQL.
/// </summary>
public sealed class EventStoreConcurrencyIntegrationTests
{
    /// <summary>
    /// Проверяет единственного победителя при создании потока и сохранение пригодности проигравшей транзакции.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после чтения единственного исходного события.</returns>
    [Fact]
    public async Task ConcurrentStreamCreationHasOneWinnerAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await ServicesAsync(postgres.GetConnectionString());
        await using var first = services.CreateAsyncScope();
        await using var second = services.CreateAsyncScope();
        await using var firstTransaction = await first.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.BeginTransactionAsync();
        await using var secondTransaction = await second.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.BeginTransactionAsync();
        var stream = new EventStreamId("ConcurrencyProbe", Guid.NewGuid());
        var firstStore = first.ServiceProvider.GetRequiredService<IEventStore>();
        var secondStore = second.ServiceProvider.GetRequiredService<IEventStore>();
        Assert.True((await firstStore.AppendAsync(stream, 0, [Event("first")])).IsSuccess);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var competing = secondStore.AppendAsync(stream, 0, [Event("second")], deadline.Token);
        await firstTransaction.CommitAsync(deadline.Token);
        var rejected = await competing;
        Assert.True(rejected.IsFailure);
        Assert.Equal(EventStoreErrors.VersionConflict(), rejected.Error);
        Assert.True((await secondStore.AppendAsync(new EventStreamId("ConcurrencyProbe", Guid.NewGuid()), 0, [Event("other")], deadline.Token)).IsSuccess);
        await secondTransaction.CommitAsync(deadline.Token);
        var saved = (await firstStore.ReadAsync(stream, cancellationToken: deadline.Token))!;
        Assert.Equal(1, saved.Version);
        Assert.Equal("probe.first.v1", Assert.Single(saved.Events).Event.EventType);
    }

    /// <summary>
    /// Проверяет конфликт двух дополнений одной ожидаемой версии без потери подтверждённой записи.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки непрерывной истории победителя.</returns>
    [Fact]
    public async Task ConcurrentAppendRejectsStaleExpectedVersionAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await ServicesAsync(postgres.GetConnectionString());
        var stream = new EventStreamId("ConcurrencyProbe", Guid.NewGuid());
        await using (var scope = services.CreateAsyncScope())
        await using (var transaction = await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.BeginTransactionAsync())
        {
            Assert.True((await scope.ServiceProvider.GetRequiredService<IEventStore>().AppendAsync(stream, 0, [Event("created")])).IsSuccess);
            await transaction.CommitAsync();
        }
        await using var first = services.CreateAsyncScope();
        await using var second = services.CreateAsyncScope();
        await using var firstTransaction = await first.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.BeginTransactionAsync();
        await using var secondTransaction = await second.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.BeginTransactionAsync();
        var winner = first.ServiceProvider.GetRequiredService<IEventStore>();
        var loser = second.ServiceProvider.GetRequiredService<IEventStore>();
        Assert.Equal(2, (await winner.AppendAsync(stream, 1, [Event("winner")])).Value);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var competing = loser.AppendAsync(stream, 1, [Event("loser")], deadline.Token);
        await firstTransaction.CommitAsync(deadline.Token);
        var rejected = await competing;
        Assert.True(rejected.IsFailure);
        Assert.Equal(EventStoreErrors.VersionConflict(), rejected.Error);
        await secondTransaction.CommitAsync(deadline.Token);
        var saved = (await winner.ReadAsync(stream, cancellationToken: deadline.Token))!;
        Assert.Equal(2, saved.Version);
        Assert.Equal(new long[] { 1, 2 }, saved.Events.Select(row => row.Version));
        Assert.Equal("probe.winner.v1", saved.Events[^1].Event.EventType);
    }

    /// <summary>
    /// Проверяет откат версии и всего пакета при повторном ID события и последующий append в той же транзакции.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки отсутствия частичной истории.</returns>
    [Fact]
    public async Task DuplicateEventIdentityRollsBackWholeBatchAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await ServicesAsync(postgres.GetConnectionString());
        await using var scope = services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IEventStore>();
        var context = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var stream = new EventStreamId("ConcurrencyProbe", Guid.NewGuid());
        var initial = Event("initial");
        await using var transaction = await context.Database.BeginTransactionAsync();
        Assert.Equal(1, (await store.AppendAsync(stream, 0, [initial])).Value);
        var failed = await store.AppendAsync(stream, 1, [Event("must-rollback"), initial]);
        Assert.True(failed.IsFailure);
        Assert.Equal(EventStoreErrors.EventAlreadyRecorded(), failed.Error);
        var unchanged = (await store.ReadAsync(stream))!;
        Assert.Equal(1, unchanged.Version);
        Assert.Single(unchanged.Events);
        var other = new EventStreamId("ConcurrencyProbe", Guid.NewGuid());
        var duplicateInOtherStream = await store.AppendAsync(other, 0, [initial]);
        Assert.True(duplicateInOtherStream.IsFailure);
        Assert.Null(await store.ReadAsync(other));
        Assert.Equal(2, (await store.AppendAsync(stream, 1, [Event("valid-after-rollback")])).Value);
        await transaction.CommitAsync();
        var saved = (await store.ReadAsync(stream))!;
        Assert.Equal(2, saved.Events.Count);
        Assert.Equal("probe.valid-after-rollback.v1", saved.Events[^1].Event.EventType);
    }

    private PendingEvent Event(string name) => new(Guid.NewGuid(), $"probe.{name}.v1", "{\"value\":1}", DateTimeOffset.UtcNow);

    private async Task<ServiceProvider> ServicesAsync(string database)
    {
        var services = new ServiceCollection().AddCatalogInfrastructure(database).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.MigrateAsync();
        return services;
    }
}
