using System.Text.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using Microsoft.AspNetCore.Authentication;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Api.Endpoints;
using ProductsFlow.Catalog.Api.Endpoints.Health;
using ProductsFlow.Catalog.Api.Grpc;
using ProductsFlow.Catalog.Api.Health;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.Application.Decorators;
using ProductsFlow.Catalog.IdentityClient;
using ProductsFlow.Catalog.Persistence.SqlServer;
using ProductsFlow.Catalog.ReadModel.Postgres;
using ProductsFlow.Catalog.Search;
using ProductsFlow.Catalog.Storage;
using ProductsFlow.Observability;
using ProductsFlow.Observability.Hardening;
using ProductsFlow.Observability.Middleware;
using ProductsFlow.Security.Identity;
using ProductsFlow.Security.Identity.Configuration;

namespace ProductsFlow.Catalog.Api;

/// <summary>
/// Модульная регистрация целевого Polyglot API-хоста Catalog:
/// Minimal API (REPR: 1 эндпоинт = 1 файл <see cref="IEndpoint"/> + Scrutor, валидация в <c>Catalog.Application</c>),
/// gRPC (<see cref="CatalogQuoteGrpcService"/>), MS SQL Server Write DB, PostgreSQL Read-Model (Dapper),
/// OpenSearch + Redis, MinIO S3, IdentityClient и Health Checks.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует полный целевой Polyglot Stack для <c>ProductsFlow.Catalog.Host.Api</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="configuration">Конфигурация хоста.</param>
    /// <param name="enableRedisCache">Включить Redis Scrutor-декоратор для 1-й страницы поиска.</param>
    /// <returns>Та же коллекция сервисов для цепочки вызовов.</returns>
    public static IServiceCollection AddCatalogApi(
        this IServiceCollection services,
        IConfiguration configuration,
        bool enableRedisCache = true)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddCatalogApplication()
            .AddCatalogImageUseCases()
            .AddCatalogSearchUseCases()
            .AddCatalogReadModelUseCases();

        services.AddCatalogSqlServerPersistence()
            .AddCatalogReadModelPostgres()
            .AddCatalogSearch(enableRedisCache: enableRedisCache)
            .AddCatalogStorage();

        if (enableRedisCache)
        {
            services.AddCatalogReadModelRedisCache();
        }

        services.AddCatalogIdentityClient();

        if (configuration.GetValue("CatalogApi:AllowLegacyIdentityTokens", false))
        {
            var identityAddress = configuration["Identity:BaseAddress"];
            services.AddIdentityTokenVerification(options =>
            {
                if (!string.IsNullOrWhiteSpace(identityAddress))
                {
                    options.BaseAddress = new Uri(identityAddress);
                }

                configuration.GetSection("Identity:Token").Bind(options);
            });
        }
        else
        {
            services.AddCatalogKeycloak(configuration, allowLoopbackHttp: false);
        }

        services.AddCatalogApiTransport();
        services.AddProductsFlowWebHardening(configuration);

        services.AddProductsFlowWebObservability(
            configuration,
            serviceName: "catalog-api",
            meterNames:
            [
                CatalogApplicationMetrics.MeterName,
                CatalogSearchMetrics.MeterName,
                CatalogIdentityClientMetrics.MeterName,
                CatalogReadModelMetrics.MeterName
            ],
            activitySourceNames:
            [
                "ProductsFlow.Messaging.RabbitMq",
                "ProductsFlow.Messaging.RabbitMq.Events"
            ]);

        services.AddHealthChecks()
            .AddCheck<SqlServerWriteReadinessHealthCheck>("sqlserver-write", tags: [GetReadinessEndpoint.ReadyTag])
            .AddCheck<PostgresReadModelReadinessHealthCheck>("postgres-readmodel",
                tags: [GetReadinessEndpoint.ReadyTag]);

        return services;
    }

    /// <summary>
    /// Регистрирует общий транспортный слой API: аутентификацию Bearer JWT, gRPC с интерцептором,
    /// JSON-настройки snake_case, обработчики ошибок, <see cref="ImageUploadReader"/>
    /// и авто-сканирование всех <see cref="IEndpoint"/> через <c>Scrutor</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogApiTransport(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (services.Any(descriptor => descriptor.ServiceType == typeof(ICatalogTenantStore)))
        {
            services.AddScoped<CatalogRequestTenant>();
            services.Replace(ServiceDescriptor.Scoped<ICatalogUnitOfWorkFactory, RequestCatalogUnitOfWorkFactory>());
        }

        services.AddAuthentication("Bearer")
            .AddScheme<AuthenticationSchemeOptions, CatalogBearerHandler>("Bearer", _ =>
            {
            });
        services.AddAuthorization();

        services.AddSingleton<CatalogGrpcExceptionInterceptor>();
        services.AddGrpc(options =>
        {
            options.Interceptors.Add<CatalogGrpcExceptionInterceptor>();
        });

        services.AddSingleton<CatalogHttpResults>();
        services.AddSingleton<CatalogActorAccessor>();
        services.AddSingleton<ImageUploadReader>();
        services.AddHealthChecks();

        // Автоматическая регистрация всех тонких REPR-эндпоинтов IEndpoint через Scrutor.
        services.Scan(scan => scan
            .FromAssemblies(typeof(IEndpoint).Assembly)
            .AddClasses(classes => classes.AssignableTo<IEndpoint>(), publicOnly: false)
            .As<IEndpoint>()
            .WithSingletonLifetime());

        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);

        return services;
    }

    /// <summary>
    /// Подключает middleware (корреляция, обработка ошибок, аутентификация/авторизация),
    /// все модульные <see cref="IEndpoint"/> маршруты и gRPC-сервис <see cref="CatalogQuoteGrpcService"/>.
    /// </summary>
    /// <param name="app">Собранное веб-приложение Catalog API.</param>
    /// <returns>То же приложение для запуска хоста.</returns>
    public static WebApplication MapCatalogApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseMiddleware<RequestContextMiddleware>();
        app.UseMiddleware<CatalogExceptionMiddleware>();
        app.UseProductsFlowWebHardening();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        if (app.Services.GetService<ICatalogTenantStore>() is not null)
        {
            app.UseMiddleware<CatalogTenantMiddleware>();
        }

        var endpoints = app.Services.GetServices<IEndpoint>();
        foreach (var endpoint in endpoints)
        {
            endpoint.MapEndpoint(app);
        }

        app.MapGrpcService<CatalogQuoteGrpcService>();
        app.MapGrpcService<CatalogReadGrpcService>();
        // Transport-only hosts can have general options without a metrics provider.
        if (app.Services.GetService<IServiceProviderIsService>()?.IsService(
                typeof(OpenTelemetry.Metrics.MeterProvider)) == true)
        {
            app.MapProductsFlowMetrics();
        }

        return app;
    }
}
