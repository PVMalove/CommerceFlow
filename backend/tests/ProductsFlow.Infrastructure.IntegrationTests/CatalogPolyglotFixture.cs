using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;
using ProductsFlow.Catalog.ReadModel.Postgres.Schema;
using ProductsFlow.TestSupport.Containers;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Общая коллекция xUnit с переиспользуемыми контейнерами Polyglot Stack Catalog
/// (MS SQL Server Write DB + PostgreSQL Read-Model DB): один запуск контейнеров на весь набор тестов вместо прогрева на каждый <c>[Fact]</c>.
/// </summary>
[CollectionDefinition(Name)]
public sealed class CatalogPolyglotCollection : ICollectionFixture<CatalogPolyglotFixture>
{
    /// <summary>
    /// Имя коллекции xUnit для Polyglot-тестов Catalog.
    /// </summary>
    public const string Name = "CatalogPolyglot";
}

/// <summary>
/// Жизненный цикл переиспользуемых контейнеров MS SQL Server и PostgreSQL Read-Model для интеграционных тестов Catalog.
/// </summary>
public sealed class CatalogPolyglotFixture : IAsyncLifetime
{
    private readonly MsSqlContainer msSql = TestInfrastructure.MsSql();
    private readonly PostgreSqlContainer readModelPostgres = TestInfrastructure.PostgreSql("catalog_read_model");

    /// <summary>
    /// Строка подключения к запущенному контейнеру MS SQL Server Write DB.
    /// </summary>
    public string SqlServerConnectionString => this.msSql.GetConnectionString();

    /// <summary>
    /// Строка подключения к запущенному контейнеру PostgreSQL Read-Model DB.
    /// </summary>
    public string ReadModelPostgresConnectionString => this.readModelPostgres.GetConnectionString();

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await Task.WhenAll(
            this.msSql.StartAsync(),
            this.readModelPostgres.StartAsync());

        var sqlOptions = new DbContextOptionsBuilder<CatalogSqlServerDbContext>()
            .UseSqlServer(SqlServerConnectionString)
            .Options;
        await using (var sqlContext = new CatalogSqlServerDbContext(sqlOptions))
        {
            if (sqlContext.Database.GetMigrations().Any())
            {
                await sqlContext.Database.MigrateAsync();
            }
            else
            {
                await sqlContext.Database.EnsureCreatedAsync();
            }
        }

        var pgOptions = new DbContextOptionsBuilder<CatalogReadModelDbContext>()
            .UseNpgsql(ReadModelPostgresConnectionString)
            .Options;
        await using (var pgContext = new CatalogReadModelDbContext(pgOptions))
        {
            if (pgContext.Database.GetMigrations().Any())
            {
                await pgContext.Database.MigrateAsync();
            }
            else
            {
                await pgContext.Database.EnsureCreatedAsync();
            }
        }
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await Task.WhenAll(
            this.msSql.DisposeAsync().AsTask(),
            this.readModelPostgres.DisposeAsync().AsTask());
    }
}
