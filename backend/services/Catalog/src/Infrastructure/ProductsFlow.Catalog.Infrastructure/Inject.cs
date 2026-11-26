using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Infrastructure.EventSourcing;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Catalog.Infrastructure.Repositories;
using ProductsFlow.Catalog.Infrastructure.Transactions;
using ProductsFlow.Kernel.Platform.EventSourcing;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.Postgres.EventSourcing;
using ProductsFlow.Persistence.Postgres.Outbox;

namespace ProductsFlow.Catalog.Infrastructure;

/// <summary>
/// Регистрация инфраструктурных зависимостей переходного PostgreSQL-адаптера Catalog
/// с пулируемой фабрикой контекстов (<c>AddPooledDbContextFactory</c>), Source-Gen кодеком событий
/// и узким ISP-читателем изображений <see cref="IProductImageReader"/> (сохраняется рабочим до переключения хостов на Шаге 5).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует пулируемый контекст Catalog, фабрику транзакций без рефлексии и репозитории PostgreSQL.
    /// </summary>
    /// <param name="services">Коллекция регистрируемых зависимостей.</param>
    /// <param name="connectionString">Строка подключения PostgreSQL; не должна попадать в журналы.</param>
    /// <returns>Та же коллекция зависимостей для продолжения регистрации.</returns>
    /// <exception cref="ArgumentNullException">Требуемая строка равна <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Требуемая строка пуста или состоит из пробелов.</exception>
    public static IServiceCollection AddCatalogInfrastructure(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        // Пулируемая фабрика контекстов EF Core (UseQueryLocks вынесен сюда, чтобы CatalogDbContext оставался stateless).
        services.AddPooledDbContextFactory<CatalogDbContext>(options =>
            options.UseNpgsql(connectionString).UseQueryLocks());

        // Scoped-фасад поверх пулируемой фабрики для Host.Migrator, CatalogProductEventMaintenance и интеграционных тестов.
        services.AddScoped(provider =>
            provider.GetRequiredService<IDbContextFactory<CatalogDbContext>>().CreateDbContext());

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICatalogCursorCodec, CatalogCursorCodec>();
        services.TryAddSingleton(static _ => new ProductEventCodec());

        services.AddScoped<IProductListQuery, PostgresProductListQuery>();
        services.AddScoped<CatalogOperationContext>();
        services.AddScoped<PostgresEventStore<CatalogDbContext>>();
        services.AddScoped<IEventStore>(provider =>
            provider.GetRequiredService<PostgresEventStore<CatalogDbContext>>());
        services.AddScoped<PostgresTransactionalEventOutbox<CatalogDbContext>>();
        services.AddScoped<ITransactionalEventOutbox>(provider =>
            provider.GetRequiredService<PostgresTransactionalEventOutbox<CatalogDbContext>>());
        services.AddScoped<ProductProjection>();
        services.AddScoped<ICatalogProductEventMaintenance, CatalogProductEventMaintenance>();
        services.AddScoped<IProductRepository, PostgresProductRepository>();
        services.AddScoped<IProductAuditReader, PostgresProductAuditReader>();
        services.AddScoped<IOwnerReadModel, PostgresOwnerReadModel>();
        services.AddScoped<IProcessedIdentityEventRepository, PostgresProcessedIdentityEventRepository>();

        services.AddSingleton<IProductImageReader, PostgresProductImageReader>();
        services.AddSingleton<PostgresCatalogUnitOfWorkFactory>();
        services.AddSingleton<ICatalogUnitOfWorkFactory>(provider =>
            provider.GetRequiredService<PostgresCatalogUnitOfWorkFactory>());
        services.AddSingleton<ICatalogTenantStore>(provider =>
            provider.GetRequiredService<PostgresCatalogUnitOfWorkFactory>());
        return services;
    }

    /// <summary>
    /// Делегирует регистрацию HTTP-адаптера Identity выделенному проекту <c>ProductsFlow.Catalog.IdentityClient</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="baseAddress">Абсолютный HTTP(S)-адрес Identity без учётных данных, query и fragment; путь запроса фиксирован от корня сервера.</param>
    /// <param name="timeout">Общий таймаут заголовков и тела; <c>null</c> выбирает пять секунд.</param>
    /// <returns>Построитель HTTP-клиента для дополнительной настройки транспорта.</returns>
    public static IHttpClientBuilder AddCatalogIdentityClient(
        this IServiceCollection services,
        Uri baseAddress,
        TimeSpan? timeout = null)
    {
        return ProductsFlow.Catalog.IdentityClient.Inject.AddCatalogIdentityClient(services, baseAddress, timeout);
    }
}
