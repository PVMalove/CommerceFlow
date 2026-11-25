using Microsoft.Extensions.DependencyInjection;

namespace ProductsFlow.Order.Infrastructure;

/// <summary>
/// Совместимый фасад регистрации инфраструктурных зависимостей сервиса, делегирующий вызовы в <see cref="Inject"/>.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Регистрирует контекст Order, репозитории и фабрику изолированных транзакций.
    /// </summary>
    /// <param name="services">Коллекция регистрируемых зависимостей.</param>
    /// <param name="connectionString">Строка подключения PostgreSQL; не должна попадать в журналы.</param>
    /// <returns>Та же коллекция зависимостей для продолжения регистрации.</returns>
    public static IServiceCollection AddOrderInfrastructure(IServiceCollection services, string connectionString) =>
        Inject.AddOrderInfrastructure(services, connectionString);

    /// <summary>
    /// Регистрирует типизированный клиент авторитетных цен Catalog без cookies, редиректов и автоматических повторов.
    /// </summary>
    /// <param name="services">Коллекция зависимостей Order.</param>
    /// <param name="baseAddress">Абсолютный HTTP(S)-адрес Catalog без учётных данных, query и fragment; путь API задаётся от корня сервера.</param>
    /// <param name="timeout">Общий таймаут заголовков и тела; <c>null</c> выбирает пять секунд.</param>
    /// <returns>Построитель клиента для дополнительной настройки транспорта.</returns>
    public static IHttpClientBuilder AddOrderCatalogClient(IServiceCollection services, Uri baseAddress,
        TimeSpan? timeout = null) =>
        Inject.AddOrderCatalogClient(services, baseAddress, timeout);
}
