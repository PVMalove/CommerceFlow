using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ProductsFlow.Catalog.ReadModel.Postgres.Schema;

/// <summary>Создаёт контекст PostgreSQL для проектирования миграций витрины Catalog.</summary>
public sealed class CatalogReadModelDbContextFactory : IDesignTimeDbContextFactory<CatalogReadModelDbContext>
{
    /// <inheritdoc />
    public CatalogReadModelDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<CatalogReadModelDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("CatalogReadModelPostgres__ConnectionString")
                       ?? "Host=localhost;Database=catalog_readmodel;Username=postgres")
            .Options);
}
