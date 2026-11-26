using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence;

/// <summary>Создаёт контекст SQL Server для проектирования миграций Catalog.</summary>
public sealed class CatalogSqlServerDbContextFactory : IDesignTimeDbContextFactory<CatalogSqlServerDbContext>
{
    /// <inheritdoc />
    public CatalogSqlServerDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<CatalogSqlServerDbContext>()
            .UseSqlServer(Environment.GetEnvironmentVariable("CatalogSqlServer__ConnectionString")
                          ?? "Server=localhost;Database=catalog;Integrated Security=true")
            .Options);
}
