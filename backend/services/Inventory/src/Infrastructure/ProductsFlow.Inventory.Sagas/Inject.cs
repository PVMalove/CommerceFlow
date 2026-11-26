using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Inventory.Worker;

namespace ProductsFlow.Inventory.Sagas;

/// <summary>
/// Точка входа DI-регистрации транспортной саги и PostgreSQL inbox (<c>inventory_inbox</c>) микросервиса Inventory.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует <c>InventoryInboxDbContext</c> в схеме <c>inventory_inbox</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="connectionString">Строка подключения PostgreSQL Inventory.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventorySagaInbox(
        this IServiceCollection services,
        string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddInventoryInbox(connectionString);
        return services;
    }
}
