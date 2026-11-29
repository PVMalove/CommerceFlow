using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Storefront.Application;
using ProductsFlow.Storefront.Host.Api.Auth;
using ProductsFlow.Storefront.Host.Api.Endpoints;
using ProductsFlow.Storefront.Host.Api.Http;
using ProductsFlow.Storefront.Infrastructure;
using ProductsFlow.Kernel.Platform.Resilience;
using ProductsFlow.Observability;
using ProductsFlow.Observability.Hardening;
using ProductsFlow.Security.Identity;

namespace ProductsFlow.Storefront.Host.Api;

/// <summary>
/// Модульная регистрация публичного HTTP-хоста <c>ProductsFlow.Storefront.Host.Api</c>:
/// каналы <c>/api/web/v1</c> и <c>/api/ios/v1</c>, OIDC/CSRF/Bearer-аутентификация,
/// пулированные gRPC-клиенты, Redis-сессии и fail-open публичный кэш, Health Probes и OpenTelemetry.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует полный композиционный граф зависимостей <c>ProductsFlow.Storefront.Host.Api</c>.
    /// </summary>
    public static IServiceCollection AddBffApi(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<BffApiOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var apiOptionsBuilder = services.AddOptions<BffApiOptions>()
            .Bind(configuration.GetSection(BffApiOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        if (configureOptions is not null)
        {
            apiOptionsBuilder.Configure(configureOptions);
        }

        services.AddOptions<BffApplicationOptions>()
            .Bind(configuration.GetSection(BffApplicationOptions.SectionName));

        services.AddBffApplication();
        services.AddBffInfrastructure(configuration);

        var keycloakAuthority = configuration["BffKeycloak:Authority"] ?? "https://sso.example.test/realms/productsflow";
        var bffAudience = configuration["BffKeycloak:BffAudience"] ?? "productsflow-bff";
        var allowLoopbackHttp = configuration.GetValue("BffKeycloak:AllowLoopbackHttp", false);
        services.AddKeycloakTokenVerification(keycloakAuthority, bffAudience, allowLoopbackHttp);

        services.AddBffApiTransport();
        services.AddProductsFlowWebHardening(configuration);

        services.AddProductsFlowWebObservability(
            configuration,
            serviceName: "storefront-api",
            meterNames: [ProductsFlowCircuitBreaker.MeterName]);

        return services;
    }

    /// <summary>
    /// Регистрирует транспортные компоненты BFF (JSON <c>snake_case</c>, аутентификатор каналов,
    /// валидатор CSRF/Origin, ограничитель конкурентности и Health Checks).
    /// </summary>
    public static IServiceCollection AddBffApiTransport(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddRouting();
        services.TryAddSingleton<BffHttpResults>();
        services.TryAddSingleton<BffOriginCsrfValidator>();
        services.TryAddSingleton<BffChannelAuthenticator>();
        services.TryAddSingleton<BffConcurrencyLimiter>();
        services.AddHealthChecks();

        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        });

        return services;
    }

    /// <summary>
    /// Подключает middleware, каналы <c>/api/web/v1</c> и <c>/api/ios/v1</c>,
    /// пробы <c>/health/live</c>, <c>/health/ready</c> и метрики <c>/metrics</c>.
    /// </summary>
    public static WebApplication MapBffApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseMiddleware<BffRequestIdMiddleware>();
        app.UseMiddleware<BffExceptionMiddleware>();
        app.UseProductsFlowWebHardening();
        app.UseRouting();

        var webGroup = app.MapGroup("/api/web/v1");
        webGroup.MapBffWebAuthEndpoints();
        webGroup.MapBffCustomerEndpoints(BffChannel.Web);

        var iosGroup = app.MapGroup("/api/ios/v1");
        iosGroup.MapBffCustomerEndpoints(BffChannel.Ios);

        app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }))
            .WithName("BffHealthLive");

        // /health/ready не выводит под из ротации при кратковременной деградации Redis,
        // чтобы iOS-канал продолжал обслуживать покупателей по валидному Bearer JWT (bff-spec §10).
        app.MapGet("/health/ready", async (
            ProductsFlow.Storefront.Application.Abstractions.IBffSessionStore sessionStore,
            CancellationToken cancellationToken) =>
        {
            var redisReady = await sessionStore.IsReadyAsync(cancellationToken);
            return Results.Ok(new
            {
                status = redisReady ? "ok" : "degraded",
                web_sessions = redisReady ? "ready" : "unavailable",
                ios_bearer = "ready"
            });
        }).WithName("BffHealthReady");

        if (app.Services.GetService<IServiceProviderIsService>()?.IsService(
                typeof(OpenTelemetry.Metrics.MeterProvider)) == true)
        {
            app.MapProductsFlowMetrics();
        }

        return app;
    }
}
