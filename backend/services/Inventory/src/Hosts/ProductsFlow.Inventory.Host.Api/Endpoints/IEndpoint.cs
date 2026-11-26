namespace ProductsFlow.Inventory.Host.Api.Endpoints;

/// <summary>
/// Модульный REPR-эндпоинт Minimal API хоста <c>ProductsFlow.Inventory.Host.Api</c>,
/// регистрируемый автоматически через <c>Scrutor</c>.
/// </summary>
public interface IEndpoint
{
    /// <summary>
    /// Регистрирует HTTP-маршрут(ы) данного эндпоинта в конвейере приложения.
    /// </summary>
    /// <param name="app">Построитель маршрутов ASP.NET Core.</param>
    void MapEndpoint(IEndpointRouteBuilder app);
}
