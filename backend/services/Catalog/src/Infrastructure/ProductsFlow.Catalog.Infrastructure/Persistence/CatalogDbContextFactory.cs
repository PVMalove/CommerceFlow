using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ProductsFlow.Catalog.Infrastructure.Persistence;

/// <summary>
/// Создаёт контекст EF CLI из переменной PRODUCTSFLOW_CATALOG_CONNECTION.
/// </summary>
public sealed class CatalogDbContextFactory : IDesignTimeDbContextFactory<CatalogDbContext>
{
    /// <inheritdoc />
    public CatalogDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("PRODUCTSFLOW_CATALOG_CONNECTION") ??
                               "Host=localhost;Database=productsflow_catalog;Username=postgres";
        var optionsBuilder = new DbContextOptionsBuilder<CatalogDbContext>();
        optionsBuilder.UseNpgsql(connectionString);
        optionsBuilder.UseQueryLocks();
        return new CatalogDbContext(optionsBuilder.Options);
    }
}
