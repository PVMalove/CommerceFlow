using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.Infrastructure;
using ProductsFlow.Security.Identity;
using ProductsFlow.Security.Identity.Configuration;

namespace ProductsFlow.Catalog.Api;

/// <summary>
/// Совместимый фасад регистрации Catalog API для переходного PostgreSQL-адаптера и существующих интеграционных тестов.
/// Для целевого Polyglot Stack (MS SQL Server + PostgreSQL Read-Model + OpenSearch + MinIO) используйте <see cref="Inject.AddCatalogApi"/>.
/// </summary>
public static class CatalogApiExtensions
{
    /// <summary>
    /// Регистрирует HTTP/gRPC API поверх переходного PostgreSQL-адаптера и проверку JWT без миграций при старте.
    /// </summary>
    /// <param name="services">Контейнер приложения.</param>
    /// <param name="connectionString">Подключение отдельной базы Catalog.</param>
    /// <param name="identityAddress">Адрес доверенного Identity.</param>
    /// <param name="configureTokens">Дополнительные параметры проверки токенов либо <c>null</c>.</param>
    /// <returns>Та же коллекция зависимостей.</returns>
    public static IServiceCollection AddCatalogHttpApi(
        this IServiceCollection services,
        string connectionString,
        Uri identityAddress,
        Action<IdentityTokenOptions>? configureTokens = null)
    {
        services.AddCatalogApplication().AddCatalogInfrastructure(connectionString);
        services.AddCatalogIdentityClient(identityAddress);
        services.AddIdentityTokenVerification(options =>
        {
            options.BaseAddress = identityAddress;
            configureTokens?.Invoke(options);
        });

        return services.AddCatalogApiTransport();
    }

    /// <summary>
    /// Подключает конвейер ошибок, аутентификацию, модульные маршруты <c>IEndpoint</c> и gRPC-сервис <c>CatalogQuoteGrpcService</c>.
    /// </summary>
    /// <param name="app">Приложение после регистрации <see cref="AddCatalogHttpApi"/>.</param>
    /// <returns>То же приложение для запуска хоста.</returns>
    public static WebApplication MapCatalogHttpApi(this WebApplication app)
    {
        return app.MapCatalogApi();
    }
}
