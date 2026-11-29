using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Identity.Application;
using ProductsFlow.Identity.Application.Decorators;
using ProductsFlow.Identity.Host.Api.Authentication;
using ProductsFlow.Identity.Host.Api.Endpoints;
using ProductsFlow.Identity.Host.Api.Endpoints.Health;
using ProductsFlow.Identity.Host.Api.Grpc;
using ProductsFlow.Identity.Host.Api.Http;
using ProductsFlow.Identity.Infrastructure;
using ProductsFlow.Identity.Infrastructure.Observability;
using ProductsFlow.Identity.Persistence.Postgres;
using ProductsFlow.Observability;
using ProductsFlow.Observability.Hardening;
using ProductsFlow.Observability.Middleware;
using ProductsFlow.Security.Identity;

namespace ProductsFlow.Identity.Host.Api;

/// <summary>
/// Модульная регистрация HTTP-хоста <c>ProductsFlow.Identity.Host.Api</c>:
/// 12 модульных REPR <see cref="IEndpoint"/> (<c>Scrutor</c>), Zero-Alloc <see cref="AuthenticatedIdentityActor"/>,
/// 2 разделённые OIDC-аудитории, PostgreSQL, CQRS без MediatR (валидация в <c>Identity.Application</c>) и OTel/Prometheus.
/// </summary>
public static class Inject
{
    /// <summary>Регистрирует полный граф зависимостей HTTP-хоста <c>ProductsFlow.Identity.Host.Api</c>.</summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <param name="allowLoopbackHttp">Разрешить loopback HTTP для discovery в тестах.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityApi(
        this IServiceCollection services,
        IConfiguration configuration,
        bool allowLoopbackHttp = false)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<IdentityApiOptions>()
            .Bind(configuration.GetSection(IdentityApiOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var authority = configuration["Keycloak:Authority"] ?? string.Empty;
        var audience = configuration["Keycloak:IdentityAudience"] ?? "identity-api";
        var profile = configuration["Keycloak:ProfileAudience"] ?? "identity-profile";
        var catalog = configuration["Keycloak:CatalogAudience"] ?? "catalog-api";
        var support = configuration["Keycloak:SupportAudience"] ?? "support-api";
        var bff = configuration["Keycloak:BffAudience"] ?? "productsflow-bff";
        var profileParties = ResolveProfileAuthorizedParties(configuration, catalog, support, bff);
        if (string.IsNullOrWhiteSpace(profile)
            || profileParties.Count == 0
            || string.Equals(profile, audience, StringComparison.Ordinal)
            || profileParties.Contains(audience)
            || profileParties.Contains(profile))
        {
            throw new InvalidOperationException(
                "Identity API, profile and downstream API clients require distinct OIDC audiences.");
        }

        services.AddIdentityApplication();
        services.AddIdentityPostgresPersistence(configuration);
        services.AddIdentityInfrastructure();

        var effectiveAllowLoopback = allowLoopbackHttp || configuration.GetValue("IdentityApi:AllowLoopbackHttp", false);
        services.AddKeycloakTokenVerification(authority, audience, effectiveAllowLoopback);

        services.AddIdentityApiTransport(audience, profile, profileParties);
        services.AddProductsFlowWebHardening(configuration);

        services.AddProductsFlowWebObservability(
            configuration,
            serviceName: "identity-api",
            meterNames:
            [
                IdentityLifecycleTelemetry.MeterName,
                IdentityApplicationMetrics.MeterName
            ],
            activitySourceNames: [IdentityLifecycleTelemetry.ActivitySourceName]);

        services.AddHealthChecks()
            .AddCheck<IdentityPostgresReadinessHealthCheck>("identity-postgres", tags: [GetReadinessEndpoint.ReadyTag]);

        return services;
    }

    /// <summary>
    /// Регистрирует транспортный слой Identity API: две схемы Bearer OIDC, JSON <c>snake_case</c>,
    /// фабрику HTTP-ответов и авто-сканирование <see cref="IEndpoint"/> через <c>Scrutor</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="adminAudience">Аудитория административного API (<c>identity-api</c>).</param>
    /// <param name="profileAudience">Аудитория профиля (<c>identity-profile</c>).</param>
    /// <param name="profileAuthorizedParties">Белый список доверенных <c>azp</c> для профиля.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityApiTransport(
        this IServiceCollection services,
        string adminAudience = "identity-api",
        string profileAudience = "identity-profile",
        IReadOnlySet<string>? profileAuthorizedParties = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var parties = profileAuthorizedParties ?? new HashSet<string>(["catalog-api", "support-api", "productsflow-bff"], StringComparer.Ordinal);

        services.AddRouting();
        services.AddGrpc();
        services.AddAuthentication()
            .AddScheme<IdentityBearerOptions, IdentityBearerHandler>(IdentityAuthSchemes.AdminScheme,
                options => options.Audience = adminAudience)
            .AddScheme<IdentityBearerOptions, IdentityBearerHandler>(IdentityAuthSchemes.ProfileScheme, options =>
            {
                options.Audience = profileAudience;
                options.AuthorizedParties = parties;
            });
        services.AddAuthorizationBuilder()
            .AddPolicy(IdentityAuthSchemes.AdminScheme,
                policy => policy.AddAuthenticationSchemes(IdentityAuthSchemes.AdminScheme).RequireAuthenticatedUser())
            .AddPolicy(IdentityAuthSchemes.ProfileScheme,
                policy => policy.AddAuthenticationSchemes(IdentityAuthSchemes.ProfileScheme).RequireAuthenticatedUser());

        services.TryAddSingleton<IdentityHttpResults>();
        services.AddHealthChecks();
        services.AddProblemDetails();

        services.Scan(scan => scan
            .FromAssemblies(typeof(IEndpoint).Assembly)
            .AddClasses(classes => classes.AssignableTo<IEndpoint>(), publicOnly: false)
            .As<IEndpoint>()
            .WithSingletonLifetime());

        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        });

        return services;
    }

    /// <summary>Подключает middleware, аутентификацию/авторизацию, все REPR-маршруты и условно <c>/metrics</c>.</summary>
    /// <param name="app">Собранное веб-приложение.</param>
    /// <returns>То же приложение.</returns>
    public static WebApplication MapIdentityApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseMiddleware<RequestContextMiddleware>();
        app.UseExceptionHandler();
        app.UseProductsFlowWebHardening();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();

        foreach (var endpoint in app.Services.GetServices<IEndpoint>())
        {
            endpoint.MapEndpoint(app);
        }

        app.MapGrpcService<IdentityProfileGrpcService>();

        if (app.Services.GetService<IServiceProviderIsService>()?.IsService(
                typeof(OpenTelemetry.Metrics.MeterProvider)) == true)
        {
            app.MapProductsFlowMetrics();
        }

        return app;
    }

    private static HashSet<string> ResolveProfileAuthorizedParties(
        IConfiguration configuration, string catalog, string support, string bff)
    {
        var configured = configuration["Keycloak:ProfileAuthorizedParties"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToHashSet(StringComparer.Ordinal);
        }

        var result = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(catalog))
        {
            result.Add(catalog);
        }

        if (!string.IsNullOrWhiteSpace(support))
        {
            result.Add(support);
        }

        if (!string.IsNullOrWhiteSpace(bff))
        {
            result.Add(bff);
        }

        return result;
    }
}
