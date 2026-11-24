using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Checkout;

namespace ProductsFlow.Order.Infrastructure.Checkout;

/// <summary>
/// Подключает application checkout к существующим репозиториям Order и MassTransit bus outbox.
/// </summary>
public static class CheckoutDependencyInjection
{
    /// <summary>
    /// Регистрирует обработчик и фабрику общей транзакции; адаптер каталога задаётся вызывающим приложением.
    /// </summary>
    /// <param name="services">Коллекция с ранее зарегистрированными AddOrderInfrastructure и AddOrderSaga.</param>
    /// <returns>Та же коллекция зависимостей для продолжения конфигурации.</returns>
    /// <remarks>До разрешения обработчика требуется зарегистрировать <see cref="ICheckoutQuoteProvider"/>. Обе схемы базы должны быть подготовлены заранее.</remarks>
    public static IServiceCollection AddOrderCheckout(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ICheckoutTransactionFactory, MassTransitCheckoutTransactionFactory>();
        services.AddTransient<CheckoutCommandHandler>();
        return services;
    }
}
