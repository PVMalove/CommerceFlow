using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Inventory.Application.Reservations;
using ProductsFlow.Inventory.Application.Reservations.Allocate;
using ProductsFlow.Inventory.Application.Reservations.Release;
using ProductsFlow.Inventory.Application.Reservations.Reserve;
using ProductsFlow.Inventory.Application.Stock.AdjustStock;

namespace ProductsFlow.Inventory.Application;

/// <summary>
/// Регистрирует прикладные сценарии Inventory и проверяемую конфигурацию срока резервирования.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Подключает обработчики корректировки, резервирования, выделения и освобождения.
    /// </summary>
    /// <param name="services">Коллекция зависимостей приложения.</param>
    /// <param name="configure">Настройка положительного TTL в минутах; <c>null</c> оставляет 15 минут.</param>
    /// <returns>Та же коллекция зависимостей.</returns>
    public static IServiceCollection AddInventoryApplication(
        this IServiceCollection services,
        Action<InventoryReservationOptions>? configure = null)
    {
        var options = services.AddOptions<InventoryReservationOptions>();

        if (configure is not null)
        {
            options.Configure(configure);
        }

        options.Validate(value => value.TimeToLiveMinutes > 0, "Reservation TTL must be positive.").ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddTransient<AdjustInventoryStockCommandHandler>();
        services.AddTransient<ReserveInventoryLinesCommandHandler>();
        services.AddTransient<AllocateInventoryReservationCommandHandler>();
        services.AddTransient<ReleaseInventoryReservationCommandHandler>();

        return services;
    }
}
