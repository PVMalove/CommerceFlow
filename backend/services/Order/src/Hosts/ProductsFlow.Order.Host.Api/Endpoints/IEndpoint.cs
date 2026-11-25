namespace ProductsFlow.Order.Host.Api.Endpoints;

/// <summary>
/// Контракт модульного Minimal API эндпоинта микросервиса Order.
/// Все реализации автоматически сканируются и регистрируются через <c>Scrutor</c> при старте хоста.
/// </summary>
public interface IEndpoint
{
    /// <summary>
    /// Регистрирует HTTP-маршруты среза в построителе маршрутов приложения.
    /// </summary>
    /// <param name="app">Построитель маршрутов ASP.NET Core.</param>
    void MapEndpoint(IEndpointRouteBuilder app);
}
