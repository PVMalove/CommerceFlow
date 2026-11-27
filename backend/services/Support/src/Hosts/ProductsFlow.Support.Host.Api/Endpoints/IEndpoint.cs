namespace ProductsFlow.Support.Host.Api.Endpoints;

/// <summary>
/// Модульный REPR-эндпоинт Minimal API хоста <c>ProductsFlow.Support.Host.Api</c>,
/// регистрируемый автоматически через <c>Scrutor</c>.
/// </summary>
public interface IEndpoint
{
    /// <summary>
    /// Регистрирует HTTP- или WebSocket-маршрут(ы) данного эндпоинта в конвейере приложения.
    /// </summary>
    /// <param name="app">Построитель маршрутов ASP.NET Core.</param>
    void MapEndpoint(IEndpointRouteBuilder app);
}
