using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using ProductsFlow.Order.Application;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Infrastructure.Checkout;
using ProductsFlow.Order.Infrastructure.Outbox;
using ProductsFlow.Order.Infrastructure.Persistence;
using ProductsFlow.Order.Infrastructure.Repositories;
using ProductsFlow.Order.Infrastructure.Transactions;

namespace ProductsFlow.Order.Infrastructure;

/// <summary>
/// Регистрация инфраструктурных зависимостей сервиса Order и делегирование модульным адаптерам.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует контекст Order, репозитории и фабрику изолированных транзакций.
    /// </summary>
    /// <param name="services">Коллекция регистрируемых зависимостей.</param>
    /// <param name="connectionString">Строка подключения PostgreSQL; не должна попадать в журналы.</param>
    /// <returns>Та же коллекция зависимостей для продолжения регистрации.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> или <paramref name="connectionString"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Требуемая строка подключения пуста или состоит из пробелов.</exception>
    public static IServiceCollection AddOrderInfrastructure(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        services.AddOrderPostgresRepositories();
        services.AddTransient<PostgresSagaOutboxPublisher>();
        return services;
    }

    /// <summary>
    /// Регистрирует <see cref="OrderDbContext"/>, scoped-репозитории и <see cref="ICheckoutUnitOfWorkFactory"/>
    /// поверх уже зарегистрированного <see cref="NpgsqlDataSource"/> без подключения фонового <see cref="PostgresSagaOutboxPublisher"/>.
    /// </summary>
    /// <param name="services">Коллекция зависимостей с зарегистрированным <see cref="NpgsqlDataSource"/>.</param>
    /// <returns>Та же коллекция зависимостей.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> равен <c>null</c>.</exception>
    public static IServiceCollection AddOrderPostgresRepositories(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDbContextFactory<OrderDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddScoped(_ => new OrderTransactionContext());
        services.TryAddScoped<ICartRepository, PostgresCartRepository>();
        services.TryAddScoped<IOrderRepository>(provider => new PostgresOrderRepository(
            provider.GetRequiredService<OrderDbContext>(),
            provider.GetRequiredService<OrderTransactionContext>().TraceContext));
        services.TryAddScoped<IIdempotencyKeyRepository, PostgresIdempotencyKeyRepository>();
        services.TryAddScoped<ISagaCommandOutboxRepository, PostgresSagaCommandOutboxRepository>();
        services.TryAddScoped(provider =>
        {
            var context = provider.GetRequiredService<OrderDbContext>();
            var transaction = context.Database.CurrentTransaction ??
                              throw new InvalidOperationException("An active order transaction is required.");
            return new PostgresProcessedMessageRepository((NpgsqlConnection)context.Database.GetDbConnection(),
                (NpgsqlTransaction)transaction.GetDbTransaction());
        });
        services.TryAddSingleton<IOrderReadStore>(provider =>
            new PostgresOrderReadStore(provider.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<PostgresCheckoutUnitOfWorkFactory>();
        services.TryAddSingleton<ICheckoutUnitOfWorkFactory>(provider =>
            provider.GetRequiredService<PostgresCheckoutUnitOfWorkFactory>());
        services.TryAddSingleton(TimeProvider.System);
        return services;
    }

    /// <summary>
    /// Делегирует регистрацию типизированного HTTP-клиента Catalog проекту <c>ProductsFlow.Order.CatalogClient</c>.
    /// </summary>
    /// <param name="services">Коллекция зависимостей Order.</param>
    /// <param name="baseAddress">Абсолютный HTTP(S)-адрес Catalog без учётных данных, query и fragment.</param>
    /// <param name="timeout">Общий таймаут заголовков и тела; <c>null</c> выбирает пять секунд.</param>
    /// <returns>Построитель клиента для дополнительной настройки транспорта.</returns>
    public static IHttpClientBuilder AddOrderCatalogClient(this IServiceCollection services, Uri baseAddress,
        TimeSpan? timeout = null) =>
        CatalogClient.Inject.AddOrderCatalogClient(services, baseAddress, timeout);

    /// <summary>
    /// Подключает прикладной сценарий оформления заказа и фабрику общей транзакции с MassTransit bus outbox.
    /// </summary>
    /// <param name="services">Коллекция с ранее зарегистрированными AddOrderInfrastructure и AddOrderSaga.</param>
    /// <returns>Та же коллекция зависимостей для продолжения конфигурации.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> равен <c>null</c>.</exception>
    public static IServiceCollection AddOrderCheckout(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOrderApplication();
        services.AddSingleton<ICheckoutTransactionFactory, MassTransitCheckoutTransactionFactory>();
        return services;
    }
}
