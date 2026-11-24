using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Catalog.Persistence.SqlServer;
using ProductsFlow.Catalog.ReadModel.Postgres;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Интеграционные тесты целевого Polyglot Stack Catalog поверх переиспользуемых контейнеров <see cref="CatalogPolyglotFixture"/>:
/// MS SQL Server Write DB (<c>UPDLOCK, READPAST, ROWLOCK</c>, Event Store, <c>decimal(18,2)</c>)
/// и выделенная PostgreSQL Read-Model БД (Dapper поверх <c>NpgsqlDataSource</c> + атомарные 4-watermark <c>ON CONFLICT</c>).
/// </summary>
[Collection(CatalogPolyglotCollection.Name)]
public sealed class CatalogPolyglotPersistenceIntegrationTests(CatalogPolyglotFixture fixture)
{
    /// <summary>
    /// Проверяет атомарную запись агрегата в MS SQL Server Write DB и неблокирующий параллельный захват Outbox
    /// через табличные хинты <c>WITH (UPDLOCK, READPAST, ROWLOCK)</c> (два конкурентных воркера не захватывают одну строку).
    /// </summary>
    /// <returns>Задача проверки MS SQL Server Write DB и Outbox.</returns>
    [Fact]
    public async Task SqlServerWriteDbAndOutboxSkipLockedClaimWorkWithoutDuplicatesAsync()
    {
        await using var provider = new ServiceCollection()
            .AddLogging()
            .AddCatalogSqlServerPersistence(configureOptions: options =>
            {
                options.ConnectionString = fixture.SqlServerConnectionString;
            })
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var uowFactory = provider.GetRequiredService<ICatalogUnitOfWorkFactory>();
        var outboxFactory = provider.GetRequiredService<IOutboxTransactionFactory>();

        var now = DateTimeOffset.UtcNow;
        var ownerId = Guid.NewGuid();
        var productId1 = Guid.NewGuid();
        var productId2 = Guid.NewGuid();

        await using (var unit = await uowFactory.BeginAsync(actorUserId: ownerId, traceContext: "polyglot-trace-1"))
        {
            var first = Product.Create(productId1, "SQL Server Phone", "Flagship", 199.95m, "phones", ownerId, now).Value;
            var second = Product.Create(productId2, "SQL Server Laptop", "Workstation", 1499.50m, "laptops", ownerId, now).Value;

            Assert.True((await unit.Products.AddAsync(first)).IsSuccess);
            Assert.True((await unit.Products.AddAsync(second)).IsSuccess);

            var reloaded = await unit.Products.GetByIdAsync(first.Id);
            Assert.NotNull(reloaded);
            Assert.Equal(199.95m, reloaded!.Price.Value);
            await unit.CommitAsync();
        }

        // Два параллельных Outbox-воркера одновременно берут по 1 строке: READPAST гарантирует отсутствие пересечений и дедлоков.
        await using var tx1 = await outboxFactory.BeginAsync(CancellationToken.None);
        var batch1 = await tx1.ClaimUnpublishedAsync(limit: 1, now.AddSeconds(1), CancellationToken.None);
        Assert.Single(batch1);

        await using var tx2 = await outboxFactory.BeginAsync(CancellationToken.None);
        var batch2 = await tx2.ClaimUnpublishedAsync(limit: 1, now.AddSeconds(1), CancellationToken.None);
        Assert.Single(batch2);

        Assert.NotEqual(batch1[0].Id, batch2[0].Id);

        await tx1.SaveAsync(batch1[0] with { PublishedAt = now.AddSeconds(2) }, CancellationToken.None);
        await tx2.SaveAsync(batch2[0] with { PublishedAt = now.AddSeconds(2) }, CancellationToken.None);
        await tx1.CommitAsync(CancellationToken.None);
        await tx2.CommitAsync(CancellationToken.None);
    }

    /// <summary>
    /// Проверяет выделенную PostgreSQL Read-Model БД:
    /// out-of-order создание черновика <c>pending</c> из события <c>Inventory</c>, дообогащение из <c>Catalog</c>/<c>Identity</c>/<c>Order</c>,
    /// отсечение устаревших версий по 4 независимым watermarks и чтение через Dapper (<c>timestamptz → DateTimeOffset</c> + сортировка <c>Popular</c>).
    /// </summary>
    /// <returns>Задача проверки PostgreSQL Read-Model БД и Dapper-читателя.</returns>
    [Fact]
    public async Task PostgresReadModelHandlesOutOfOrderWatermarksAndDapperPopularSortingAsync()
    {
        await using var provider = new ServiceCollection()
            .AddLogging()
            .AddCatalogReadModelPostgres(configureOptions: options =>
            {
                options.ConnectionString = fixture.ReadModelPostgresConnectionString;
            })
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var projector = provider.GetRequiredService<ICatalogProductCardProjector>();
        var reader = provider.GetRequiredService<ICatalogProductCardReader>();

        var productId = ProductId.Create(Guid.NewGuid()).Value;
        var ownerId = OwnerId.Create(Guid.NewGuid()).Value;
        var createdAt = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
        var soldAt = createdAt.AddMinutes(30);
        var uniqueCategory = $"rm-{Guid.NewGuid():N}";

        // 1. Out-of-order: событие склада Inventory приходит РАНЬШЕ product.created.v2 -> создаётся скрытый черновик 'pending'.
        Assert.True(await projector.ApplyInventoryStockAsync(productId, availableStock: 18, reservedStock: 2, inventoryVersion: 10));
        // Устаревшее событие склада (version 5 < 10) идемпотентно игнорируется!
        Assert.False(await projector.ApplyInventoryStockAsync(productId, availableStock: 999, reservedStock: 0, inventoryVersion: 5));

        // 2. Событие Order: фиксируем продажи (version 20), затем дубль (version 20) не должен удвоить счётчик!
        Assert.True(await projector.ApplyOrderCompletedAsync(productId, soldDelta: 7, soldAtUtc: soldAt, orderEventVersion: 20));
        Assert.False(await projector.ApplyOrderCompletedAsync(productId, soldDelta: 7, soldAtUtc: soldAt, orderEventVersion: 20));

        // 3. Приходит снимок Catalog -> черновик активируется с сохранением накопленных остатков и продаж.
        var state = new ProductState(
            productId,
            ProductName.Create("Dapper ReadModel Keyboard").Value,
            "Mechanical",
            ProductPrice.Create(129.99m).Value,
            ProductCategory.Create(uniqueCategory).Value,
            ownerId,
            ProductStatus.Active,
            SearchRevision.Create(1).Value,
            createdAt);

        Assert.True(await projector.UpsertCatalogSnapshotAsync(state));
        Assert.Equal(1, await projector.ApplyOwnerStateAsync(ownerId, role: "admin", isActive: true, outboxVersion: 5));

        // 4. Чтение через Dapper (Singleton NpgsqlDataSource) проверяет все 4 источника и DateTimeOffset!
        var card = await reader.GetByIdAsync(productId);
        Assert.NotNull(card);
        Assert.Equal("Dapper ReadModel Keyboard", card!.Name);
        Assert.Equal(129.99m, card.Price);
        Assert.Equal("admin", card.OwnerRole);
        Assert.True(card.OwnerIsActive);
        Assert.Equal(18, card.AvailableStock);
        Assert.Equal(2, card.ReservedStock);
        Assert.Equal(7, card.TotalSoldCount);
        Assert.Equal(soldAt, card.LastSoldAtUtc);

        var page = await reader.ListAsync(new ProductCardListCriteria(
            Limit: 10,
            Category: uniqueCategory,
            MinPrice: 100m,
            MaxPrice: 200m,
            OnlyInStock: true,
            Sort: CatalogProductCardSortOption.Popular,
            AfterCursor: null));

        var listed = Assert.Single(page.Items);
        Assert.Equal(productId.Value, listed.ProductId);
        Assert.Equal(7, listed.TotalSoldCount);
    }
}
