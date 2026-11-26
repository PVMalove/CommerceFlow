namespace ProductsFlow.Identity.Host.Api.Endpoints;

/// <summary>
/// Модульный REPR-эндпоинт HTTP API микросервиса Identity, регистрируемый автоматически через <c>Scrutor</c>.
/// </summary>
public interface IEndpoint
{
    /// <summary>Подключает маршрут эндпоинта в <paramref name="app"/>.</summary>
    /// <param name="app">Построитель маршрутов ASP.NET Core.</param>
    void MapEndpoint(IEndpointRouteBuilder app);
}
