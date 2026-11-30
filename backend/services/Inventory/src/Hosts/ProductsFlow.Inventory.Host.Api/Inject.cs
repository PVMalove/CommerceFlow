using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ProductsFlow.Inventory.Application;
using ProductsFlow.Inventory.Application.Decorators;
using ProductsFlow.Inventory.Host.Api.Authentication;
using ProductsFlow.Inventory.Host.Api.Endpoints;
using ProductsFlow.Inventory.Host.Api.Endpoints.Health;
using ProductsFlow.Inventory.Host.Api.Http;
using ProductsFlow.Inventory.Infrastructure;
using ProductsFlow.Inventory.Messaging.Kafka;
using ProductsFlow.Inventory.Persistence.Postgres;
using ProductsFlow.Inventory.ReadModel.MongoDb;
using ProductsFlow.Observability;
using ProductsFlow.Observability.Hardening;
using ProductsFlow.Observability.Middleware;
using ProductsFlow.Security.Identity;

namespace ProductsFlow.Inventory.Host.Api;

/// <summary>
/// Параметры HTTP-хоста <c>ProductsFlow.Inventory.Host.Api</c>.
/// </summary>
public sealed class InventoryApiOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "InventoryApi";

    /// <summary>
    /// Порт HTTP-сервера Kestrel.
    /// </summary>
    [Range(1, 65535)]
    public int HttpPort { get; set; } = 8080;
}

/// <summary>
/// Проверка готовности PostgreSQL Write DB для <c>/health/ready</c>.
/// </summary>
/// <param name="probe">Сетевой зонд PostgreSQL.</param>
public sealed class InventoryPostgresReadinessHealthCheck(InventoryPostgresReadinessProbe probe) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await probe.CheckAsync(cancellationToken)
                ? HealthCheckResult.Healthy("Inventory PostgreSQL is reachable.")
                : HealthCheckResult.Unhealthy("Inventory PostgreSQL probe returned false.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Inventory PostgreSQL is unavailable.", exception);
        }
    }
}

/// <summary>
/// Проверка готовности MongoDB Read-Model БД (<c>{ ping: 1 }</c>) для <c>/health/ready</c>.
/// </summary>
/// <param name="probe">Сетевой зонд MongoDB Read-Model БД.</param>
public sealed class InventoryMongoReadinessHealthCheck(IInventoryMongoReadinessProbe probe) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await probe.CheckAsync(cancellationToken)
                ? HealthCheckResult.Healthy("Inventory MongoDB Read-Model is reachable.")
                : HealthCheckResult.Unhealthy("Inventory MongoDB Read-Model probe returned false.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Inventory MongoDB Read-Model is unavailable.", exception);
        }
    }
}

/// <summary>
/// Модульная регистрация HTTP-хоста <c>ProductsFlow.Inventory.Host.Api</c>:
/// 6 REPR Minimal API <see cref="IEndpoint"/> (<c>Scrutor</c>), Zero-Alloc <see cref="AuthenticatedInventoryActor"/>,
/// <c>snake_case</c> JSON, PostgreSQL Write DB, MongoDB Read-Model, Kafka и OTel/Prometheus (валидация в <c>Inventory.Application</c>).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует полный граф зависимостей HTTP-хоста <c>ProductsFlow.Inventory.Host.Api</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventoryApi(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<InventoryApiOptions>()
            .Bind(configuration.GetSection(InventoryApiOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddInventoryUseCases(options =>
            configuration.GetSection("Inventory:Reservation").Bind(options));
        services.AddInventoryReadQueries();
        services.AddInventoryPostgresPersistence(configuration);
        services.AddInventoryMongoReadModel(configuration);
        services.AddInventoryKafkaMessaging(configuration);

        var connectionString = configuration["InventoryPostgres:ConnectionString"]
            ?? configuration.GetConnectionString("Inventory");
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddInventoryInfrastructure(connectionString);
        }

        var authority = configuration["Keycloak:Authority"] ?? string.Empty;
        var audience = configuration["Keycloak:InventoryAudience"] ?? "inventory-api";
        var allowLoopbackHttp = configuration.GetValue("InventoryApi:AllowLoopbackHttp", false);
        services.AddKeycloakTokenVerification(authority, audience, allowLoopbackHttp);
        services.TryAddSingleton<IInventoryActorResolver, AccessTokenInventoryActorResolver>();

        services.AddInventoryApiTransport();
        services.AddProductsFlowWebHardening(configuration);

        services.AddProductsFlowWebObservability(
            configuration,
            serviceName: "inventory-api",
            activitySourceNames: [InventoryKafkaDiagnostics.SourceName],
            meterNames:
            [
                InventoryApplicationMetrics.MeterName,
                InventoryKafkaDiagnostics.SourceName,
                InventoryMongoMetrics.MeterName
            ]);

        services.AddHealthChecks()
            .AddCheck<InventoryPostgresReadinessHealthCheck>("inventory-postgres", tags: [GetReadinessEndpoint.ReadyTag])
            .AddCheck<InventoryMongoReadinessHealthCheck>("inventory-mongodb", tags: [GetReadinessEndpoint.ReadyTag]);

        return services;
    }

    /// <summary>
    /// Регистрирует транспортный слой Inventory API: Bearer-аутентификацию, JSON <c>snake_case</c>,
    /// фабрику HTTP-ответов и авто-сканирование <see cref="IEndpoint"/> через <c>Scrutor</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventoryApiTransport(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddRouting();
        services.AddAuthentication("Bearer")
            .AddScheme<AuthenticationSchemeOptions, InventoryBearerHandler>("Bearer", _ => { });
        services.AddAuthorization();

        services.TryAddSingleton<InventoryHttpResults>();
        services.AddHealthChecks();

        services.Scan(scan => scan
            .FromAssemblies(typeof(IEndpoint).Assembly)
            .AddClasses(classes => classes.AssignableTo<IEndpoint>(), publicOnly: false)
            .As<IEndpoint>()
            .WithSingletonLifetime());

        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        });

        return services;
    }

    /// <summary>
    /// Подключает middleware корреляции и обработки ошибок, аутентификацию/авторизацию,
    /// все модульные <see cref="IEndpoint"/> маршруты и условно публикует <c>/metrics</c>.
    /// </summary>
    /// <param name="app">Собранное веб-приложение.</param>
    /// <returns>То же приложение.</returns>
    public static WebApplication MapInventoryApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseMiddleware<RequestContextMiddleware>();
        app.UseMiddleware<InventoryExceptionMiddleware>();
        app.UseProductsFlowWebHardening();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();

        foreach (var endpoint in app.Services.GetServices<IEndpoint>())
        {
            endpoint.MapEndpoint(app);
        }

        if (app.Services.GetService<IServiceProviderIsService>()?.IsService(
                typeof(OpenTelemetry.Metrics.MeterProvider)) == true)
        {
            app.MapProductsFlowMetrics();
        }

        return app;
    }
}
