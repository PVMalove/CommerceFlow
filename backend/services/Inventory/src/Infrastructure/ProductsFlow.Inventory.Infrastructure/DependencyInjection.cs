using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Inventory.Domain.Repositories;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Infrastructure.Persistence;
using ProductsFlow.Inventory.Infrastructure.Repositories;
using ProductsFlow.Inventory.Infrastructure.Transactions;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.Postgres.Outbox;

namespace ProductsFlow.Inventory.Infrastructure;

/// <summary>
/// Регистрирует контекст, репозитории и транзакционную границу Inventory.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Подключает инфраструктуру с одним scoped-контекстом на unit of work.
    /// </summary>
    /// <param name="services">Коллекция зависимостей сервиса.</param>
    /// <param name="connectionString">Подключение отдельной базы Inventory, исключённое из журналов.</param>
    /// <returns>Та же коллекция зависимостей.</returns>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> пуст или состоит из пробелов.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="connectionString"/> равен <c>null</c>.</exception>
    public static IServiceCollection AddInventoryInfrastructure(this IServiceCollection services,
        string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<InventoryDbContext>(options => options.UseNpgsql(connectionString));
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<InventoryOperationContext>();
        services.AddScoped<IInventoryRepository, PostgresInventoryRepository>();
        services.AddScoped<IReservationRepository, PostgresReservationRepository>();
        services.AddScoped<PostgresTransactionalEventOutbox<InventoryDbContext>>();
        services.AddScoped<ITransactionalEventOutbox>(provider =>
            provider.GetRequiredService<PostgresTransactionalEventOutbox<InventoryDbContext>>());
        services.AddSingleton<PostgresInventoryUnitOfWorkFactory>();
        services.AddSingleton<IInventoryUnitOfWorkFactory>(provider =>
            provider.GetRequiredService<PostgresInventoryUnitOfWorkFactory>());

        return services;
    }
}
