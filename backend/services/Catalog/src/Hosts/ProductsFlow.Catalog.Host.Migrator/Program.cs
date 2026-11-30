using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Search;
using ProductsFlow.Catalog.Host.Migrator;
using ProductsFlow.Catalog.Infrastructure.EventSourcing;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;
using ProductsFlow.Catalog.ReadModel.Postgres;
using ProductsFlow.Catalog.ReadModel.Postgres.Routing;
using ProductsFlow.Catalog.ReadModel.Postgres.Schema;
using ProductsFlow.Catalog.Storage;
using ProductsFlow.Observability.Core;

string[] supportedCommands =
[
    "--migrate",
    "--migrate-read-model",
    "--bootstrap-storage",
    "--reindex-search",
    "--import-product-history",
    "--rebuild-product-projections"
];

var selectedCommands = args
    .Where(argument => supportedCommands.Contains(argument, StringComparer.Ordinal))
    .ToArray();

if (selectedCommands.Length != 1)
{
    throw new ArgumentException(
        "Specify exactly one maintenance command: --migrate, --migrate-read-model, --bootstrap-storage, --reindex-search, --import-product-history, or --rebuild-product-projections.");
}

var command = selectedCommands[0];
var hostArgs = args
    .Where(argument => !supportedCommands.Contains(argument, StringComparer.Ordinal))
    .ToArray();

var builder = Host.CreateApplicationBuilder(hostArgs);
builder.Services.AddProductsFlowObservability(
    builder.Configuration,
    serviceName: "catalog-migrator");

if (command == "--migrate-read-model")
{
    builder.Services.AddCatalogReadModelPostgres();
    using var readModelHost = builder.Build();
    await MigrateReadModelAsync(readModelHost.Services);
    return;
}

if (command == "--bootstrap-storage")
{
    builder.Services.AddCatalogStorageBootstrapper();
    using var storageHost = builder.Build();
    var storageLogger = storageHost.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CatalogMigrator");
    var storage = storageHost.Services.GetRequiredService<MinioProductImageStorage>();
    await storage.EnsureBucketExistsAsync();
    storageLogger.LogInformation("Бакет объектного хранилища изображений Catalog успешно проверен/создан");
    return;
}

if (command == "--reindex-search")
{
    builder.Services.AddCatalogSearchReindexMigrator();
    using var reindexHost = builder.Build();
    var reindexLogger = reindexHost.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CatalogMigrator");
    var sqlFactory = reindexHost.Services.GetRequiredService<IDbContextFactory<CatalogSqlServerDbContext>>();
    var reindexer = reindexHost.Services.GetRequiredService<IProductSearchReindexer>();

    await reindexer.BeginReindexAsync();
    var indexedCount = 0;

    await using (var db = await sqlFactory.CreateDbContextAsync())
    {
        var activeOwners = await db.Owners.AsNoTracking()
            .Where(owner => owner.IsActive)
            .Select(owner => owner.UserId)
            .ToHashSetAsync();

        await foreach (var row in db.Products.AsNoTracking().OrderBy(product => product.Id).AsAsyncEnumerable())
        {
            var snapshot = new ProductSearchSnapshot(
                row.Id,
                row.UserId,
                row.Name,
                row.Description,
                row.Category,
                row.Price,
                row.IsActive,
                row.SearchRevision,
                row.CreatedAt) { TenantId = row.TenantId };
            await reindexer.IndexRebuildAsync(snapshot, activeOwners.Contains(row.UserId));
            indexedCount++;
        }
    }

    await reindexer.CompleteReindexAsync();
    reindexLogger.LogInformation("Zero-downtime переиндексация OpenSearch завершена: {IndexedCount} товаров",
        indexedCount);
    return;
}

var useLegacyPostgres = string.Equals(
    builder.Configuration["CatalogMigrator:PersistenceProvider"],
    "PostgresLegacy",
    StringComparison.OrdinalIgnoreCase);

if (command == "--migrate" && !useLegacyPostgres)
{
    builder.Services.AddCatalogPolyglotMigrator();
    using var polyglotHost = builder.Build();
    var polyglotLogger = polyglotHost.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CatalogMigrator");

    await using (var sqlContext = await polyglotHost.Services
                     .GetRequiredService<IDbContextFactory<CatalogSqlServerDbContext>>()
                     .CreateDbContextAsync())
    {
        await sqlContext.Database.MigrateAsync();

        polyglotLogger.LogInformation("Схема MS SQL Server (Write DB Catalog) успешно применена");
    }

    await MigrateReadModelAsync(polyglotHost.Services);

    return;
}

var connectionString = builder.Configuration.GetConnectionString("Catalog")
                       ?? throw new InvalidOperationException("ConnectionStrings:Catalog is required.");

builder.Services.AddCatalogMigrator(connectionString);

using var host = builder.Build();
var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CatalogMigrator");

await using var scope = host.Services.CreateAsyncScope();
var context = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();

if (command == "--migrate")
{
    await context.Database.MigrateAsync();
    logger.LogInformation("Миграции переходной базы данных PostgreSQL Catalog успешно применены");
    return;
}

if ((await context.Database.GetPendingMigrationsAsync()).Any())
{
    throw new InvalidOperationException("Apply Catalog migrations with --migrate before maintenance.");
}

var maintenance = scope.ServiceProvider.GetRequiredService<ICatalogProductEventMaintenance>();
if (command == "--import-product-history")
{
    var importedCount = await maintenance.ImportAllAsync();
    logger.LogInformation("Импортированы исходные состояния {ProductCount} товаров", importedCount);
    return;
}

var rebuiltCount = await maintenance.RebuildAllAsync();
logger.LogInformation("Восстановлены проекции {ProductCount} потоков товара", rebuiltCount);

static async Task MigrateReadModelAsync(IServiceProvider services)
{
    var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("CatalogMigrator");
    var router = services.GetService<ICatalogReadModelShardRouter>();
    if (router is not null)
    {
        var shards = router.GetAllPrimaryShards();
        foreach (var (shardId, primaryDataSource) in shards)
        {
            var options = new DbContextOptionsBuilder<CatalogReadModelDbContext>()
                .UseNpgsql(primaryDataSource, npgsql =>
                    npgsql.MigrationsAssembly(typeof(CatalogReadModelDbContext).Assembly.FullName))
                .Options;
            await using var shardContext = new CatalogReadModelDbContext(options);
            await shardContext.Database.MigrateAsync();
            logger.LogInformation("Схема PostgreSQL Read-Model БД (шард '{ShardId}') успешно применена", shardId);
        }

        return;
    }

    var factory = services.GetRequiredService<IDbContextFactory<CatalogReadModelDbContext>>();
    await using var context = await factory.CreateDbContextAsync();
    await context.Database.MigrateAsync();
    logger.LogInformation("Схема PostgreSQL Read-Model БД (catalog_product_cards) успешно применена");
}
