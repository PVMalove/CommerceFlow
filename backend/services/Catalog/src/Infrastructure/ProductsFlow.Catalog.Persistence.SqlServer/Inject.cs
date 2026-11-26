using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Persistence.SqlServer.EventSourcing;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;
using ProductsFlow.Catalog.Persistence.SqlServer.Repositories;
using ProductsFlow.Catalog.Persistence.SqlServer.Transactions;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.SqlServer;
using ProductsFlow.Persistence.SqlServer.Configuration;
using ProductsFlow.Persistence.SqlServer.Outbox;

namespace ProductsFlow.Catalog.Persistence.SqlServer;

/// <summary>
/// Регистрирует целевой адаптер хранения MS SQL Server для write-стороны Catalog
/// с пулируемой фабрикой контекстов (<c>AddPooledDbContextFactory</c>), <c>IOptionsMonitor&lt;T&gt;</c>
/// и фабрикой транзакций Outbox (<c>WITH (UPDLOCK, READPAST, ROWLOCK)</c>).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует MS SQL Server адаптер Catalog по секции конфигурации с валидацией параметров на старте.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="sectionName">Секция конфигурации SQL Server Catalog.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров.</param>
    /// <returns>Та же коллекция сервисов для цепочки регистраций.</returns>
    public static IServiceCollection AddCatalogSqlServerPersistence(
        this IServiceCollection services,
        string sectionName = CatalogSqlServerOptions.SectionName,
        Action<CatalogSqlServerOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddSqlServerPersistence();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICatalogCursorCodec, CatalogCursorCodec>();
        services.TryAddSingleton<SqlServerProductEventCodec>();

        // IOptionsMonitor<T> (Singleton): hot-reload без штрафа на запрос + ValidateOnStart.
        var optionsBuilder = services.AddOptions<CatalogSqlServerOptions>()
            .BindConfiguration(sectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        // Важно: осознанно НЕ включаем EnableRetryOnFailure() для пулируемой транзакционной фабрики,
        // т.к. EF Core запрещает пользовательский BeginTransactionAsync() поверх SqlServerRetryingExecutionStrategy.
        services.AddPooledDbContextFactory<CatalogSqlServerDbContext>((provider, dbOptions) =>
        {
            var sqlOptions = provider.GetRequiredService<IOptionsMonitor<CatalogSqlServerOptions>>().CurrentValue;
            dbOptions.UseSqlServer(sqlOptions.ConnectionString, sql =>
            {
                sql.CommandTimeout(sqlOptions.CommandTimeoutSeconds);
                sql.MigrationsAssembly(typeof(CatalogSqlServerDbContext).Assembly.FullName);
            });
        });

        services.AddSingleton<SqlServerCatalogUnitOfWorkFactory>();
        services.AddSingleton<ICatalogUnitOfWorkFactory>(provider =>
            provider.GetRequiredService<SqlServerCatalogUnitOfWorkFactory>());
        services.AddSingleton<ICatalogTenantStore>(provider =>
            provider.GetRequiredService<SqlServerCatalogUnitOfWorkFactory>());
        services.AddSingleton<IProductImageReader, SqlServerProductImageReader>();
        services.AddSingleton<IOwnerSearchStateStore, SqlServerOwnerSearchStateStore>();
        services.AddSingleton<IOutboxTransactionFactory>(provider =>
        {
            var catalogOptions = provider.GetRequiredService<IOptionsMonitor<CatalogSqlServerOptions>>().CurrentValue;
            var persistenceOptions = provider.GetRequiredService<IOptionsMonitor<SqlServerPersistenceOptions>>();
            return new SqlServerOutboxTransactionFactory(catalogOptions.ConnectionString, persistenceOptions);
        });

        return services;
    }
}
