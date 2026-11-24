using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.Entities;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Catalog.Infrastructure;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Persistence.Postgres.Outbox;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверки миграции, транзакций, проекции владельцев и витрины Catalog на PostgreSQL.
/// </summary>
public class CatalogPersistenceIntegrationTests
{
    /// <summary>
    /// Проверяет применение и откат EF-миграции и отдельные DI-области с контекстом аудита.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task MigrationsAndDependencyInjectionPreserveAtomicDataAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        await using (var schema = Context(connectionString))
        {
            await schema.Database.MigrateAsync();
            Assert.Empty(await schema.Database.GetPendingMigrationsAsync());
            Assert.False(schema.Database.HasPendingModelChanges());
            await schema.GetService<IMigrator>().MigrateAsync("0");
            await schema.Database.MigrateAsync();
        }

        await using var provider = new ServiceCollection().AddCatalogInfrastructure(connectionString)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var factory = provider.GetRequiredService<ICatalogUnitOfWorkFactory>();
        var actor = Guid.NewGuid();
        ProductId productId;
        var now = DateTimeOffset.UtcNow;
        await using (var unit = await factory.BeginAsync(actorUserId: actor, traceContext: "catalog-trace"))
        {
            var created = Product.Create(Guid.NewGuid(), "Product", "Description", 12.5m, "Category", Guid.NewGuid(), now).Value;
            Assert.True((await unit.Products.AddAsync(created)).IsSuccess);
            productId = created.Id;
            Assert.Empty((await unit.Products.GetByIdAsync(productId))!.Events);
            Assert.Equal(actor, Assert.Single(await unit.Audit.GetByProductAsync(productId.Value)).ActorUserId);
            await unit.CommitAsync();
        }

        await using var source = NpgsqlDataSource.Create(connectionString);
        await using (var abandoned = await factory.BeginAsync())
        {
            var product = (await abandoned.Products.GetByIdAsync(productId, forUpdate: true))!;
            Assert.True(product.Update(now.AddMinutes(1), name: "Changed").IsSuccess);
            Assert.True((await abandoned.Products.SaveAsync(product)).IsSuccess);
        }

        await using (var verify = await factory.BeginAsync())
        {
            var current = (await verify.Products.GetByIdAsync(productId))!;
            Assert.Equal("Product", current.Name.Value);
            Assert.Single(await verify.Audit.GetByProductAsync(productId.Value));
            Assert.Equal("invalid_price", current.Update(now.AddMinutes(2), price: -1m).Error.Code);
            Assert.Equal("already_active", current.Activate(now.AddMinutes(3)).Error.Code);
        }

        await using var outbox = await new PostgresOutboxFactory(source).BeginAsync(default);
        var message = Assert.Single(await outbox.ClaimUnpublishedAsync(10, DateTimeOffset.UtcNow, default));
        Assert.Equal("product.created.v2", message.EventType);
        Assert.Equal("catalog-trace", message.TraceContext);
    }

    /// <summary>
    /// Проверяет откат составной записи при недопустимом trace context с последующей фиксацией пригодной транзакции.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task InvalidTraceContextRollsBackCompositeWriteAndTransactionRemainsUsableAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await MigrateAsync(postgres.GetConnectionString());
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await using var provider = Services(postgres.GetConnectionString());
        var factory = provider.GetRequiredService<ICatalogUnitOfWorkFactory>();
        var owner = Guid.NewGuid();
        await using (var unit = await factory.BeginAsync(traceContext: "\0"))
        {
            Assert.True(await unit.Owners.ApplyAsync(owner, "user", true, 1));
            var product = Product.Create(Guid.NewGuid(), "Product", "", 10m, "Category", owner, DateTimeOffset.UtcNow).Value;
            await Assert.ThrowsAsync<DbUpdateException>(() => unit.Products.AddAsync(product));
            Assert.Empty((await unit.Products.ListAsync(10)).Items);
            Assert.True(await unit.Owners.ApplyAsync(owner, null, false, 2));
            await unit.CommitAsync();
        }

        await using var verify = await factory.BeginAsync();
        Assert.False((await verify.Owners.GetAsync(owner))!.IsActive);
        await using var outbox = await new PostgresOutboxFactory(source).BeginAsync(default);
        Assert.Empty(await outbox.ClaimUnpublishedAsync(10, DateTimeOffset.UtcNow, default));
    }

    /// <summary>
    /// Проверяет частичные события, холодный добор и конкурирующую устаревшую версию владельца.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task OwnerProjectionRejectsStaleConcurrentEventsAndPreservesOmittedFieldsAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await MigrateAsync(postgres.GetConnectionString());
        await using var provider = Services(postgres.GetConnectionString());
        var factory = provider.GetRequiredService<ICatalogUnitOfWorkFactory>();
        var owner = Guid.NewGuid();
        await using (var first = await factory.BeginAsync())
        await using (var second = await factory.BeginAsync())
        {
            Assert.True(await first.Owners.ApplyAsync(owner, "admin", false, 20));
            var stale = second.Owners.ApplyAsync(owner, "user", true, 10);
            Assert.NotSame(stale, await Task.WhenAny(stale, Task.Delay(150)));
            await first.CommitAsync();
            Assert.False(await stale);
            Assert.False(await second.Owners.ApplyAsync(owner, "user", true, 0));
            Assert.False(await second.Owners.ApplyAsync(owner, "user", true, 20));
            Assert.True(await second.Owners.ApplyAsync(owner, null, true, 21));
            await second.CommitAsync();
        }

        await using var verify = await factory.BeginAsync();
        var snapshot = (await verify.Owners.GetAsync(owner))!;
        Assert.Equal("admin", snapshot.Role);
        Assert.True(snapshot.IsActive);
        Assert.Equal(21, snapshot.LastAppliedOutboxId);
        var cold = Guid.NewGuid();
        Assert.True(await verify.Owners.ApplyAsync(cold, "user", true, 0));
        Assert.True(await verify.Owners.ApplyAsync(cold, null, false, 1));
        Assert.False((await verify.Owners.GetAsync(cold))!.IsActive);
    }

    /// <summary>
    /// Проверяет навигацию вперёд и назад, одинаковые цены, фильтры и скрытие неизвестных владельцев.
    /// </summary>
    /// <param name="sort">Проверяемый порядок витрины.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Theory]
    [InlineData(ProductListSortOption.Newest)]
    [InlineData(ProductListSortOption.PriceAsc)]
    [InlineData(ProductListSortOption.PriceDesc)]
    public async Task KeysetPaginationAndVisibilityMatchSourceAsync(ProductListSortOption sort)
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await MigrateAsync(postgres.GetConnectionString());
        await using var provider = Services(postgres.GetConnectionString());
        var factory = provider.GetRequiredService<ICatalogUnitOfWorkFactory>();
        var cursorCodec = provider.GetRequiredService<ICatalogCursorCodec>();
        await using var unit = await factory.BeginAsync();
        var owner = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await unit.Owners.ApplyAsync(owner, "user", true, 1);
        for (var index = 0; index < 7; index++)
        {
            var item = Product.Create(Guid.NewGuid(), $"Product {index}", "", index / 2, "Category", owner, now.AddSeconds(index)).Value;
            Assert.True((await unit.Products.AddAsync(item)).IsSuccess);
        }

        Assert.True((await unit.Products.AddAsync(
            Product.Create(Guid.NewGuid(), "Unknown owner", "", 1m, "Category", Guid.NewGuid(), now).Value)).IsSuccess);
        var inactive = Guid.NewGuid();
        await unit.Owners.ApplyAsync(inactive, "user", false, 1);
        Assert.True((await unit.Products.AddAsync(
            Product.Create(Guid.NewGuid(), "Inactive owner", "", 1m, "Category", inactive, now).Value)).IsSuccess);

        var hidden = Product.Create(Guid.NewGuid(), "Inactive product", "", 1m, "Category", owner, now).Value;
        Assert.True((await unit.Products.AddAsync(hidden)).IsSuccess);
        Assert.True(hidden.Deactivate(now.AddMinutes(1)).IsSuccess);
        Assert.True((await unit.Products.SaveAsync(hidden)).IsSuccess);

        var all = await unit.Products.ListAsync(100, sort: sort);
        Assert.Equal(7, all.Items.Count);
        var first = await unit.Products.ListAsync(3, sort: sort);
        Assert.False(first.PageInfo.HasPrev);
        Assert.True(first.PageInfo.HasMore);
        var second = await unit.Products.ListAsync(3, after: cursorCodec.Decode(first.PageInfo.NextCursor, sort).Value, sort: sort);
        var third = await unit.Products.ListAsync(3, after: cursorCodec.Decode(second.PageInfo.NextCursor, sort).Value, sort: sort);
        Assert.False(third.PageInfo.HasMore);
        Assert.Single(third.Items);
        Assert.Equal(all.Items.Select(item => item.Id), first.Items.Concat(second.Items).Concat(third.Items).Select(item => item.Id));
        var previous = await unit.Products.ListAsync(3, before: cursorCodec.Decode(second.PageInfo.PrevCursor, sort).Value, sort: sort);
        Assert.Equal(first.Items.Select(item => item.Id), previous.Items.Select(item => item.Id));
        Assert.False(previous.PageInfo.HasPrev);
        Assert.All(
            (await unit.Products.ListAsync(100, category: "Category", minPrice: 1, maxPrice: 2, sort: sort)).Items,
            item => Assert.InRange(item.Price.Value, 1m, 2m));
        Assert.Empty((await unit.Products.ListAsync(10, category: "Missing", sort: sort)).Items);
    }

    /// <summary>
    /// Проверяет сериализацию замен изображения и сохранение аудита после каскадного удаления товара.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task ImageChangesSerializeAndAuditSurvivesProductDeletionAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await MigrateAsync(postgres.GetConnectionString());
        await using var provider = Services(postgres.GetConnectionString());
        var factory = provider.GetRequiredService<ICatalogUnitOfWorkFactory>();
        ProductId productId;
        var actor = OwnerId.Create(Guid.NewGuid()).Value;
        var now = DateTimeOffset.UtcNow;
        await using (var seed = await factory.BeginAsync())
        {
            var created = Product.Create(Guid.NewGuid(), "Product", "", 10m, "Category", actor.Value, now).Value;
            Assert.True((await seed.Products.AddAsync(created)).IsSuccess);
            productId = created.Id;
            await seed.CommitAsync();
        }

        await using (var first = await factory.BeginAsync())
        await using (var second = await factory.BeginAsync())
        {
            var firstImage = ProductImage.Create(productId, "first", ImageContentType.Png, ImageSizeBytes.Create(100).Value, now, now).Value;
            var secondImage = ProductImage.Create(productId, "second", ImageContentType.Jpeg, ImageSizeBytes.Create(200).Value, now, now).Value;
            var original = await first.Products.UpsertProductImageAsync(firstImage, actor);
            var competing = second.Products.UpsertProductImageAsync(secondImage, actor);
            Assert.NotSame(competing, await Task.WhenAny(competing, Task.Delay(150)));
            await first.CommitAsync();
            var updated = await competing;
            Assert.Equal(original.CreatedAtUtc, updated.CreatedAtUtc);
            await second.CommitAsync();
        }

        await using (var verify = await factory.BeginAsync(actorUserId: actor.Value))
        {
            Assert.Equal("second", (await verify.Products.GetProductImageAsync(productId))!.S3Key);
            Assert.Single(await verify.Products.GetProductImagesByIdsAsync([productId, ProductId.NewId()]));
            var toDelete = (await verify.Products.GetByIdAsync(productId, forUpdate: true))!;
            Assert.True(toDelete.MarkDeleted(now.AddMinutes(1)).IsSuccess);
            Assert.True((await verify.Products.SaveAsync(toDelete)).IsSuccess);
            Assert.Null(await verify.Products.GetProductImageAsync(productId));
            var audit = await verify.Audit.GetByProductAsync(productId.Value);
            Assert.Equal(4, audit.Count);
            Assert.Equal("deleted", audit[0].Action);
            Assert.Equal(actor.Value, audit[0].ActorUserId);
            Assert.Equal(2, audit.Count(entry => entry.Action == "image_updated"));
            await verify.CommitAsync();
        }
    }

    private static ServiceProvider Services(string connectionString)
    {
        return new ServiceCollection()
            .AddCatalogInfrastructure(connectionString)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static CatalogDbContext Context(string connectionString)
    {
        return new CatalogDbContext(new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql(connectionString).Options);
    }

    private static async Task MigrateAsync(string connectionString)
    {
        await using var context = Context(connectionString);
        await context.Database.MigrateAsync();
    }
}
