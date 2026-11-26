using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Identity.Infrastructure;
using ProductsFlow.Identity.Infrastructure.Observability;
using ProductsFlow.Identity.Keycloak;
using ProductsFlow.Identity.Persistence.Postgres;
using ProductsFlow.Observability.Core;

namespace ProductsFlow.Identity.Host.KeycloakWorker;

/// <summary>
/// Модульная регистрация изолированного хоста <c>ProductsFlow.Identity.Host.KeycloakWorker</c>
/// (Keycloak Admin REST Revocation / Reactivation / Reconciliation + SLO Sampler, без RabbitMQ и без ASP.NET Core).
/// </summary>
public static class Inject
{
    /// <summary>Регистрирует полный граф зависимостей <c>Host.KeycloakWorker</c> из конфигурации.</summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityKeycloakWorker(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<KeycloakLifecycleWorkerOptions>()
            .Bind(configuration.GetSection(KeycloakLifecycleWorkerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddIdentityPostgresPersistence(configuration);
        services.AddIdentityKeycloakAdminClient(configuration);
        services.AddIdentityKeycloakJobs();
        services.AddHostedService<KeycloakLifecycleWorker>();

        services.AddProductsFlowObservability(
            configuration,
            serviceName: "identity-keycloak-worker",
            meterNames: [IdentityLifecycleTelemetry.MeterName],
            activitySourceNames: [IdentityLifecycleTelemetry.ActivitySourceName]);

        return services;
    }

    /// <summary>Подключает клиент Keycloak Admin REST, фоновые очереди и воркер жизненного цикла Keycloak.</summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configure">Делегат настройки параметров Keycloak.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityKeycloakRevocation(
        this IServiceCollection services,
        Action<KeycloakRevocationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<KeycloakLifecycleWorkerOptions>()
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddIdentityKeycloakAdminClient(configure);
        services.AddIdentityKeycloakJobs();
        services.AddHostedService<KeycloakLifecycleWorker>();
        return services;
    }
}
