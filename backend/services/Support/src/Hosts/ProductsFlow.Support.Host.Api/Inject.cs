using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ProductsFlow.Observability;
using ProductsFlow.Observability.Hardening;
using ProductsFlow.Observability.Middleware;
using ProductsFlow.Support.Application;
using ProductsFlow.Support.Application.Decorators;
using ProductsFlow.Support.Host.Api.Endpoints;
using ProductsFlow.Support.Host.Api.Endpoints.Health;
using ProductsFlow.Support.Host.Api.Http;
using ProductsFlow.Support.IdentityClient;
using ProductsFlow.Support.Persistence.Postgres;
using ProductsFlow.Support.Realtime.Redis;
using ProductsFlow.Support.Storage.Audio;

namespace ProductsFlow.Support.Host.Api;

/// <summary>
/// Параметры HTTP/WebSocket хоста <c>ProductsFlow.Support.Host.Api</c>.
/// </summary>
public sealed class SupportApiOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "SupportApi";

    /// <summary>
    /// Порт HTTP/WebSocket сервера Kestrel.
    /// </summary>
    [Range(1, 65535)]
    public int HttpPort { get; set; } = 8080;
}

/// <summary>
/// Проверка готовности PostgreSQL Support (<c>SELECT 1</c>) для <c>/health/ready</c>.
/// </summary>
/// <param name="probe">Сетевой зонд PostgreSQL Support.</param>
public sealed class SupportPostgresReadinessHealthCheck(ISupportPostgresReadinessProbe probe) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await probe.CheckAsync(cancellationToken)
                ? HealthCheckResult.Healthy("Support PostgreSQL is reachable.")
                : HealthCheckResult.Unhealthy("Support PostgreSQL probe returned false.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Support PostgreSQL is unavailable.", exception);
        }
    }
}

/// <summary>
/// Проверка готовности Redis Support (<c>PING</c>) для <c>/health/ready</c>.
/// </summary>
/// <param name="probe">Сетевой зонд Redis Support.</param>
public sealed class SupportRedisReadinessHealthCheck(ISupportRedisReadinessProbe probe) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await probe.CheckAsync(cancellationToken)
                ? HealthCheckResult.Healthy("Support Redis is reachable.")
                : HealthCheckResult.Unhealthy("Support Redis probe returned false.");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Support Redis is unavailable.", exception);
        }
    }
}

/// <summary>
/// Модульная регистрация веб-хоста <c>ProductsFlow.Support.Host.Api</c>:
/// 16 REPR Minimal API <see cref="IEndpoint"/> (<c>Scrutor</c>), Zero-Alloc <c>AuthenticatedSupportActor</c>,
/// <see cref="SupportExceptionMiddleware"/>, пробы <c>/health/live</c> + <c>/health/ready</c> и OTel/Prometheus.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует граф зависимостей веб-хоста Support (без фоновых воркеров Telegram/Whisper).
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportHostApi(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<SupportApiOptions>()
            .Bind(configuration.GetSection(SupportApiOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSupportApplication();
        services.AddSupportPostgresPersistence(configuration);
        services.AddSupportAudioStorage(configuration);
        services.AddSupportRedisRealtime(configuration);
        services.AddSupportIdentityClient(configuration);
        services.AddSupportApiTransport();
        services.AddProductsFlowWebHardening(configuration);

        services.AddProductsFlowWebObservability(
            configuration,
            serviceName: "support-api",
            meterNames: [SupportApplicationMetrics.MeterName]);

        services.AddHealthChecks()
            .AddCheck<SupportPostgresReadinessHealthCheck>("support-postgres", tags: [GetReadinessEndpoint.ReadyTag])
            .AddCheck<SupportRedisReadinessHealthCheck>("support-redis", tags: [GetReadinessEndpoint.ReadyTag]);

        return services;
    }

    /// <summary>
    /// Регистрирует транспортный слой Support API: маршрутизацию, JSON-конвертер enum,
    /// проверки готовности и авто-сканирование всех <see cref="IEndpoint"/> через <c>Scrutor</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportApiTransport(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddLogging();
        services.AddRouting();
        services.AddHealthChecks();

        services.Scan(scan => scan
            .FromAssemblies(typeof(IEndpoint).Assembly)
            .AddClasses(classes => classes.AssignableTo<IEndpoint>(), publicOnly: false)
            .As<IEndpoint>()
            .WithSingletonLifetime());

        services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false)));

        return services;
    }

    /// <summary>
    /// Подключает middleware корреляции и RFC 9457 обработки исключений, WebSockets,
    /// все модульные REPR <see cref="IEndpoint"/> маршруты и условно публикует <c>/metrics</c>.
    /// </summary>
    /// <param name="app">Собранное веб-приложение.</param>
    /// <param name="mapApplicationEndpoints">Подключать прикладные REST/WebSocket маршруты (<c>true</c> по умолчанию).</param>
    /// <returns>То же приложение.</returns>
    public static WebApplication MapSupportApi(this WebApplication app, bool mapApplicationEndpoints = true)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseMiddleware<RequestContextMiddleware>();
        app.UseMiddleware<SupportExceptionMiddleware>();
        app.UseProductsFlowWebHardening();
        app.UseRouting();

        if (mapApplicationEndpoints)
        {
            app.UseWebSockets();
        }

        foreach (var endpoint in app.Services.GetServices<IEndpoint>())
        {
            if (!mapApplicationEndpoints && endpoint is not (GetLivenessEndpoint or GetReadinessEndpoint))
            {
                continue;
            }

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
