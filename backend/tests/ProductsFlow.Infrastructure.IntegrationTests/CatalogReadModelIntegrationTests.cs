using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.ReadModel.Postgres;
using ProductsFlow.Catalog.ReadModel.Postgres.Schema;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>Проверяет миграции и обработку повторной доставки витрины Catalog на PostgreSQL.</summary>
public sealed class CatalogReadModelIntegrationTests
{
    /// <summary>Состояние владельца применяется до создания товара, а продажи суммируются при любом порядке доставки.</summary>
    [Fact]
    public async Task AppliesIndependentOwnerVersionsAndDeduplicatesOutOfOrderSalesAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();

        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddCatalogReadModelPostgres(configureOptions: options =>
            options.ConnectionString = postgres.GetConnectionString());
        using var host = builder.Build();
        var factory = host.Services.GetRequiredService<IDbContextFactory<CatalogReadModelDbContext>>();
        var legacyProductId = ProductsFlow.Catalog.Domain.ValueObjects.ProductId.Create(Guid.NewGuid()).Value;
        var legacyOwnerId = Guid.NewGuid();
        await using (var database = await factory.CreateDbContextAsync())
        {
            var initialMigration = Assert.Single(database.Database.GetMigrations(),
                migration => migration.EndsWith("InitialCatalogReadModel", StringComparison.Ordinal));
            var migrator = database.GetService<IMigrator>();
            await migrator.MigrateAsync(initialMigration);
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO catalog_product_cards
                    (product_id, name, description, price, category, status, created_at_utc, owner_id, owner_role,
                     owner_is_active, owner_projection_version, total_sold_count, order_projection_version)
                VALUES ({legacyProductId.Value}, 'Legacy', '', 10, 'Books', 'active', NOW(), {legacyOwnerId}, 'user',
                        true, 5, 7, 9);
                """);
            await database.Database.MigrateAsync();
            await database.Database.MigrateAsync();
            Assert.Empty(await database.Database.GetPendingMigrationsAsync());
            Assert.False(database.Database.HasPendingModelChanges());
        }

        var now = DateTimeOffset.UtcNow;
        var ownerId = Guid.NewGuid();
        var product = Product.Create(Guid.NewGuid(), "Product", "", 10m, "Books", ownerId, now).Value;
        Assert.True(product.IsActive);
        var owner = product.OwnerId;
        var projector = host.Services.GetRequiredService<ICatalogProductCardProjector>();
        var reader = host.Services.GetRequiredService<ICatalogProductCardReader>();

        var legacyOwner = ProductsFlow.Catalog.Domain.ValueObjects.OwnerId.Create(legacyOwnerId).Value;
        await projector.ApplyOwnerStateAsync(legacyOwner, null, false, 4);
        Assert.False(await projector.ApplyOrderCompletedAsync(legacyProductId, 2, now, 8));
        var legacyCard = await reader.GetByIdAsync(legacyProductId);
        Assert.NotNull(legacyCard);
        Assert.True(legacyCard.OwnerIsActive);
        Assert.Equal(7, legacyCard.TotalSoldCount);

        await projector.ApplyOwnerStateAsync(owner, null, true, 10);
        await projector.ApplyOwnerStateAsync(owner, "admin", null, 9);
        await projector.ApplyOwnerStateAsync(owner, null, false, 8);
        Assert.True(await projector.UpsertCatalogSnapshotAsync(product.Snapshot()));
        var record = await reader.GetByIdAsync(product.Id);
        Assert.NotNull(record);
        Assert.True(record.OwnerIsActive);
        Assert.Equal("admin", record.OwnerRole);

        var criteria = new ProductCardListCriteria(10, null, null, null, false,
            CatalogProductCardSortOption.Popular, null);
        Assert.Contains((await reader.ListAsync(criteria)).Items, item => item.ProductId == product.Id.Value);

        Assert.True(await projector.ApplyOrderCompletedAsync(product.Id, 3, now, 12));
        Assert.True(await projector.ApplyOrderCompletedAsync(product.Id, 2, now.AddMinutes(-1), 11));
        Assert.False(await projector.ApplyOrderCompletedAsync(product.Id, 3, now, 12));
        Assert.Equal(5, (await reader.GetByIdAsync(product.Id))!.TotalSoldCount);

        var tenant = Guid.NewGuid();
        var otherTenant = Guid.NewGuid();
        var scopedProduct = Product.Create(Guid.NewGuid(), "Tenant product", "", 10m, "Books", ownerId, now).Value;
        var snapshot = scopedProduct.Snapshot() with { TenantId = tenant };
        Assert.True(await projector.UpsertCatalogSnapshotAsync(snapshot));
        Assert.Null(await reader.GetByIdInTenantAsync(otherTenant, scopedProduct.Id, CancellationToken.None));
        Assert.NotNull(await reader.GetByIdInTenantAsync(tenant, scopedProduct.Id, CancellationToken.None));
        Assert.Null(await reader.GetByIdInTenantAsync(tenant, legacyProductId, CancellationToken.None));
        Assert.Single((await reader.ListAsync(criteria with { TenantId = tenant })).Items);
        Assert.Empty((await reader.ListAsync(criteria with { TenantId = otherTenant })).Items);

        Assert.True(scopedProduct.Update(now.AddSeconds(1), name: "Cross-tenant event").IsSuccess);
        Assert.False(await projector.UpsertCatalogSnapshotAsync(scopedProduct.Snapshot() with { TenantId = otherTenant }));
        Assert.False(await projector.MarkDeletedInTenantAsync(
            otherTenant, scopedProduct.Id, scopedProduct.SearchRevision, CancellationToken.None));
        Assert.False(await projector.ApplyInventoryStockAsync(scopedProduct.Id, 3, 1, 50));
        Assert.False(await projector.ApplyOrderCompletedAsync(scopedProduct.Id, 3, now, 50));
        await projector.ApplyImageMetadataAsync(scopedProduct.Id, "legacy/wrong.png", now);
        Assert.Null((await reader.GetByIdInTenantAsync(tenant, scopedProduct.Id, CancellationToken.None))!.ImageS3Key);

        await projector.ApplyOwnerStateAsync(owner, null, false, 13);
        Assert.DoesNotContain((await reader.ListAsync(criteria)).Items, item => item.ProductId == product.Id.Value);
    }
}
