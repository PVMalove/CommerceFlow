using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Identity.Persistence.Postgres;
using ProductsFlow.Observability.Core;

namespace ProductsFlow.Identity.Host.Migrator;

/// <summary>Модульная регистрация хоста миграций <c>ProductsFlow.Identity.Host.Migrator</c> (Workstation GC, без ASP.NET Core).</summary>
public static class Inject
{
    /// <summary>Регистрирует зависимости PreSync Job миграции PostgreSQL Identity.</summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityMigrator(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<IdentityMigratorOptions>()
            .Bind(configuration.GetSection(IdentityMigratorOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddIdentityPostgresPersistence(configuration);
        services.AddScoped<IdentityMigrationRunner>();

        services.AddProductsFlowObservability(
            configuration,
            serviceName: "identity-migrator");

        return services;
    }
}
