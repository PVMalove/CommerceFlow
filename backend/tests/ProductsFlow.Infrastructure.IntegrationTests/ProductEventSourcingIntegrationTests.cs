using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Catalog.Api;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Catalog.Infrastructure;
using ProductsFlow.Catalog.Infrastructure.EventSourcing;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Kernel.Platform.EventSourcing;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.Postgres.Outbox;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверяет event store как источник состояния Catalog, восстановление витрины и атомарность истории/outbox.
/// </summary>
public sealed class ProductEventSourcingIntegrationTests
{
    /// <summary>
    /// Проверяет источник истины в истории, восстановление повреждённой витрины и сохранение истории после удаления.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после восстановления и повторного чтения tombstone.</returns>
    [Fact]
    public async Task HistoryRestoresProjectionAndRetainsDeletedProductsAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        var database = postgres.GetConnectionString();
        await using var services = await ServicesAsync(database);
        var units = services.GetRequiredService<ICatalogUnitOfWorkFactory>();
        var owner = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        ProductId id;
        await using (var unit = await units.BeginAsync(actorUserId: actor, traceContext: "event-trace"))
        {
            await unit.Owners.ApplyAsync(owner, "user", true, 1);
            var created = Product.Create(Guid.NewGuid(), "Initial", "Description", 10m, "Books", owner, now).Value;
            Assert.True((await unit.Products.AddAsync(created)).IsSuccess);
            id = created.Id;
            Assert.Equal(1, created.Version);
            Assert.Equal(1, created.ExpectedVersion);
            Assert.Empty(created.Changes);
            Assert.Empty(created.Events);
            await unit.CommitAsync();
        }

        await using (var unit = await units.BeginAsync())
        {
            var product = (await unit.Products.GetByIdAsync(id, forUpdate: true))!;
            Assert.True(product.Update(now.AddMinutes(1), name: "Updated", price: 20m).IsSuccess);
            Assert.True((await unit.Products.SaveAsync(product)).IsSuccess);
            await unit.CommitAsync();
        }

        await using (var probe = Probe(database))
        {
            await probe.Products.Where(row => row.Id == id.Value).ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.Name, "Corrupted projection")
                .SetProperty(row => row.Price, 999d)
                .SetProperty(row => row.SearchRevision, 999));
        }

        await using (var unit = await units.BeginAsync())
        {
            var restored = (await unit.Products.GetByIdAsync(id))!;
            Assert.Equal("Updated", restored.Name.Value);
            Assert.Equal(20m, restored.Price.Value);
            Assert.Equal(2, restored.Version);
            Assert.Equal(2, restored.SearchRevision.Value);
        }

        await using (var scope = services.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IEventStore>();
            var before = (await store.ReadAsync(new EventStreamId(Product.AggregateTypeName, id.Value)))!;
            Assert.Equal(actor, before.Events[0].Event.ActorId);
            Assert.Equal("event-trace", before.Events[0].Event.TraceContext);
            var identities = before.Events.Select(row => row.Event.EventId).ToArray();
            Assert.True(await scope.ServiceProvider.GetRequiredService<ICatalogProductEventMaintenance>().RebuildAsync(id.Value));
            var after = (await store.ReadAsync(new EventStreamId(Product.AggregateTypeName, id.Value)))!;
            Assert.Equal(identities, after.Events.Select(row => row.Event.EventId));
            Assert.Equal(2, after.Version);
        }

        await using (var unit = await units.BeginAsync())
        {
            var listed = Assert.Single((await unit.Products.ListAsync(10)).Items);
            Assert.Equal("Updated", listed.Name.Value);
            Assert.Equal(20m, listed.Price.Value);
            Assert.Equal(2, (await unit.Audit.GetByProductAsync(id.Value)).Count);

            var product = (await unit.Products.GetByIdAsync(id, forUpdate: true))!;
            Assert.True(product.Deactivate(now.AddMinutes(2)).IsSuccess);
            Assert.True((await unit.Products.SaveAsync(product)).IsSuccess);

            Assert.True(product.Activate(now.AddMinutes(3)).IsSuccess);
            Assert.True((await unit.Products.SaveAsync(product)).IsSuccess);

            Assert.True(product.MarkDeleted(now.AddMinutes(4)).IsSuccess);
            Assert.True((await unit.Products.SaveAsync(product)).IsSuccess);
            await unit.CommitAsync();
        }

        await using (var scope = services.CreateAsyncScope())
        {
            var stream = (await scope.ServiceProvider.GetRequiredService<IEventStore>().ReadAsync(new EventStreamId(Product.AggregateTypeName, id.Value)))!;
            Assert.Equal(5, stream.Version);
            var archived = scope.ServiceProvider.GetRequiredService<ProductEventCodec>().Restore(stream);
            Assert.True(archived.IsDeleted);
            Assert.Empty(archived.Changes);
            Assert.Empty(archived.Events);
            Assert.True(await scope.ServiceProvider.GetRequiredService<ICatalogProductEventMaintenance>().RebuildAsync(id.Value));
        }

        await using (var unit = await units.BeginAsync())
        {
            Assert.Null(await unit.Products.GetByIdAsync(id));
            Assert.Null(await unit.Products.GetByIdAsync(default));
            Assert.Empty((await unit.Products.ListAsync(10)).Items);
            Assert.Equal(5, (await unit.Audit.GetByProductAsync(id.Value)).Count);
        }

        await using var source = Npgsql.NpgsqlDataSource.Create(database);
        var outboxFactory = new PostgresOutboxFactory(source);
        await using var outbox = await outboxFactory.BeginAsync(default);
        var messages = await outbox.ClaimUnpublishedAsync(20, DateTimeOffset.UtcNow, default);
        Assert.Equal(5, messages.Count);
        Assert.DoesNotContain(messages, message => message.EventType == "product.imported.v1");
        Assert.Equal("product.deleted.v2", messages[^1].EventType);
        Assert.Equal(3, messages[^1].Payload.Count);
    }

    /// <summary>
    /// Проверяет явный импорт прежней схемы без выдуманной истории и CLI восстановления без настроек Identity/RabbitMQ.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после идемпотентного импорта и восстановления.</returns>
    [Fact]
    public async Task ImportsLegacyBaselineAndRebuildsThroughStandaloneCommandsAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        var database = postgres.GetConnectionString();
        await using (var context = new CatalogDbContext(new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql(database).Options))
        {
            await context.GetService<IMigrator>().MigrateAsync("20261122101839_IdentityEventInbox");
        }

        var legacyRow = new CatalogProductProbeRow(
            Guid.NewGuid(),
            "Legacy",
            "Existing state",
            12.5d,
            "Books",
            Guid.NewGuid(),
            true,
            17,
            DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        var expectedState = new ProductState(
            ProductId.Create(legacyRow.Id).Value,
            ProductName.Create(legacyRow.Name).Value,
            legacyRow.Description,
            ProductPrice.Create(12.5m).Value,
            ProductCategory.Create(legacyRow.Category).Value,
            OwnerId.Create(legacyRow.UserId).Value,
            ProductStatus.Active,
            SearchRevision.Create(17).Value,
            legacyRow.CreatedAt);

        await using (var probe = Probe(database))
        {
            probe.Products.Add(legacyRow);
            await probe.SaveChangesAsync();
        }

        await using var services = await ServicesAsync(database);
        await using (var scope = services.CreateAsyncScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<ICatalogProductEventMaintenance>().HasUnimportedProductsAsync());
        }

        await using (var unit = await services.GetRequiredService<ICatalogUnitOfWorkFactory>().BeginAsync())
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => unit.Products.GetByIdAsync(expectedState.Id));
        }

        await RunCommandAsync(database, "--import-product-history");
        await RunCommandAsync(database, "--import-product-history");
        await using (var scope = services.CreateAsyncScope())
        {
            var stream = (await scope.ServiceProvider.GetRequiredService<IEventStore>().ReadAsync(new EventStreamId(Product.AggregateTypeName, legacyRow.Id)))!;
            Assert.Equal("product.imported.v1", Assert.Single(stream.Events).Event.EventType);
            var product = scope.ServiceProvider.GetRequiredService<ProductEventCodec>().Restore(stream);
            Assert.Equal(expectedState, product.Snapshot());
            Assert.Equal(1, product.Version);
            Assert.Equal(17, product.SearchRevision.Value);
            Assert.False(await scope.ServiceProvider.GetRequiredService<ICatalogProductEventMaintenance>().HasUnimportedProductsAsync());
        }

        await using (var probe = Probe(database))
        {
            await probe.Products.ExecuteDeleteAsync();
        }

        await RunCommandAsync(database, "--rebuild-product-projections");
        await using (var probe = Probe(database))
        {
            Assert.Equal(legacyRow, await probe.Products.SingleAsync());
        }

        await using var source = Npgsql.NpgsqlDataSource.Create(database);
        await using (var outbox = await new PostgresOutboxFactory(source).BeginAsync(default))
        {
            Assert.Empty(await outbox.ClaimUnpublishedAsync(10, DateTimeOffset.UtcNow, default));
        }

        await using (var unit = await services.GetRequiredService<ICatalogUnitOfWorkFactory>().BeginAsync())
        {
            var product = (await unit.Products.GetByIdAsync(expectedState.Id, forUpdate: true))!;
            Assert.True(product.Update(DateTimeOffset.UtcNow, name: "After import").IsSuccess);
            Assert.True((await unit.Products.SaveAsync(product)).IsSuccess);
            await unit.CommitAsync();
        }

        await using (var scope = services.CreateAsyncScope())
        {
            var stream = (await scope.ServiceProvider.GetRequiredService<IEventStore>().ReadAsync(new EventStreamId(Product.AggregateTypeName, legacyRow.Id)))!;
            Assert.Equal(2, stream.Version);
            Assert.Equal(18, scope.ServiceProvider.GetRequiredService<ProductEventCodec>().Restore(stream).SearchRevision.Value);
        }
    }

    /// <summary>
    /// Проверяет откат истории, витрины, аудита и реально записанного outbox с последующим продолжением внешней транзакции.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после успешного повторного изменения в том же unit of work.</returns>
    [Fact]
    public async Task FailureAfterOutboxAppendRollsBackWholeOperationAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        var database = postgres.GetConnectionString();
        var failure = new OutboxAppendFailureProbe();
        await using var services = await ServicesAsync(database, registrations =>
        {
            registrations.AddScoped<ITransactionalEventOutbox>(provider => new FailAfterOutboxAppend(
                provider.GetRequiredService<PostgresTransactionalEventOutbox<CatalogDbContext>>(),
                failure));
        });
        var units = services.GetRequiredService<ICatalogUnitOfWorkFactory>();
        var owner = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await using (var unit = await units.BeginAsync())
        {
            await unit.Owners.ApplyAsync(owner, "user", true, 1);
            var failedItem = Product.Create(Guid.NewGuid(), "Failed item", "", 1m, "Books", owner, now).Value;
            await Assert.ThrowsAsync<InvalidOperationException>(() => unit.Products.AddAsync(failedItem));
            Assert.Empty((await unit.Products.ListAsync(10)).Items);
            Assert.Empty(await unit.Audit.GetByProductAsync(failure.FailedAggregateId));
            Assert.Null(await unit.Products.GetByIdAsync(ProductId.Create(failure.FailedAggregateId).Value));

            var successfulItem = Product.Create(Guid.NewGuid(), "Successful item", "", 2m, "Books", owner, now).Value;
            Assert.True((await unit.Products.AddAsync(successfulItem)).IsSuccess);
            await unit.CommitAsync();
        }

        await using (var scope = services.CreateAsyncScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<IEventStore>().ReadAsync(new EventStreamId(Product.AggregateTypeName, failure.FailedAggregateId)));
        }

        await using var source = Npgsql.NpgsqlDataSource.Create(database);
        await using var outbox = await new PostgresOutboxFactory(source).BeginAsync(default);
        Assert.Single(await outbox.ClaimUnpublishedAsync(10, DateTimeOffset.UtcNow, default));
    }

    private async Task<ServiceProvider> ServicesAsync(string database, Action<IServiceCollection>? configure = null)
    {
        var registrations = new ServiceCollection();
        registrations.AddCatalogInfrastructure(database);
        configure?.Invoke(registrations);
        var services = registrations.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.MigrateAsync();
        return services;
    }

    private CatalogProductProbeContext Probe(string database)
    {
        return new CatalogProductProbeContext(new DbContextOptionsBuilder<CatalogProductProbeContext>().UseNpgsql(database).Options);
    }

    private async Task RunCommandAsync(string database, string command)
    {
        var testAssembly = typeof(ProductEventSourcingIntegrationTests).Assembly.Location;
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[]
        {
            "exec", "--runtimeconfig", Path.ChangeExtension(testAssembly, ".runtimeconfig.json"),
            "--depsfile", Path.ChangeExtension(testAssembly, ".deps.json"),
            typeof(ProductsFlow.Catalog.Host.Migrator.Inject).Assembly.Location, command
        })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["CatalogMigrator__PersistenceProvider"] = "PostgresLegacy";
        start.Environment["ConnectionStrings__Catalog"] = database;
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("Identity__", StringComparison.OrdinalIgnoreCase)
                     || key.StartsWith("RabbitMq__", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(key);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }

        Assert.True(process.ExitCode == 0, await errors + await output);
    }
}
