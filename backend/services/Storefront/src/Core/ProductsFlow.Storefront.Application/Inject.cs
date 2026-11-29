using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Storefront.Application.Services;

namespace ProductsFlow.Storefront.Application;

/// <summary>
/// Регистрация прикладного слоя BFF (<see cref="BffCustomerFacade"/> и часы <see cref="TimeProvider"/>).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует прикладные сервисы BFF.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddBffApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<BffCustomerFacade>();
        return services;
    }
}
