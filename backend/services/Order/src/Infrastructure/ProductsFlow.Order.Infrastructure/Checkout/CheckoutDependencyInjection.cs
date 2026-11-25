using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Order.Application.Abstractions;

namespace ProductsFlow.Order.Infrastructure.Checkout;

/// <summary>
/// Совместимый фасад подключения application checkout, делегирующий вызов в <see cref="Inject.AddOrderCheckout"/>.
/// </summary>
public static class CheckoutDependencyInjection
{
    /// <summary>
    /// Регистрирует обработчик и фабрику общей транзакции; адаптер каталога задаётся вызывающим приложением.
    /// </summary>
    /// <param name="services">Коллекция с ранее зарегистрированными AddOrderInfrastructure и AddOrderSaga.</param>
    /// <returns>Та же коллекция зависимостей для продолжения конфигурации.</returns>
    /// <remarks>До разрешения обработчика требуется зарегистрировать <see cref="ICheckoutQuoteProvider"/>. Обе схемы базы должны быть подготовлены заранее.</remarks>
    public static IServiceCollection AddOrderCheckout(IServiceCollection services) =>
        Inject.AddOrderCheckout(services);
}
