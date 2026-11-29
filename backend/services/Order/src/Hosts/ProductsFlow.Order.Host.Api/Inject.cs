using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Observability;
using ProductsFlow.Observability.Hardening;
using ProductsFlow.Observability.Middleware;
using ProductsFlow.Order.Application;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Decorators;
using ProductsFlow.Order.CatalogClient;
using ProductsFlow.Order.Host.Api.Authentication;
using ProductsFlow.Order.Host.Api.Endpoints;
using ProductsFlow.Order.Host.Api.Endpoints.Health;
using ProductsFlow.Order.Host.Api.Grpc;
using ProductsFlow.Order.Host.Api.Health;
using ProductsFlow.Order.Host.Api.Http;
using ProductsFlow.Order.Infrastructure;
using ProductsFlow.Order.Infrastructure.Checkout;
using ProductsFlow.Order.Messaging.Kafka;
using ProductsFlow.Order.Persistence.Postgres;
using ProductsFlow.Security.Identity;

namespace ProductsFlow.Order.Host.Api;

/// <summary>
/// Модульная регистрация HTTP-хоста <c>ProductsFlow.Order.Host.Api</c>:
/// Minimal API (REPR <see cref="IEndpoint"/> + <c>Scrutor</c>, валидация в <c>Order.Application</c>),
/// PostgreSQL write/outbox адаптер, типизированный клиент Catalog, каркас Kafka, проверка JWT и Health Probes.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует полный композиционный граф зависимостей <c>ProductsFlow.Order.Host.Api</c>.
    /// Не запускает фоновый <c>OrderSagaTimeoutWorker</c> и не регистрирует <c>PostgresSagaOutboxPublisher</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <param name="sectionName">Имя секции параметров HTTP-хоста.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров хоста.</param>
    /// <returns>Та же коллекция сервисов для цепочки вызовов.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> или <paramref name="configuration"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sectionName"/> пуст или состоит из пробелов.</exception>
    public static IServiceCollection AddOrderApi(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = OrderApiOptions.SectionName,
        Action<OrderApiOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        var optionsBuilder = services.AddOptions<OrderApiOptions>()
            .Bind(configuration.GetSection(sectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.AddOrderApplication();
        services.AddOrderCartUseCases();
        services.AddOrderManagementUseCases();
        services.AddOrderPostgresPersistence(configuration);
        services.TryAddSingleton<IOrderReadStore>(provider =>
            new ProductsFlow.Order.Infrastructure.Repositories.PostgresOrderReadStore(
                provider.GetRequiredService<OrderReadOnlyDataSource>().DataSource));
        services.AddOrderPostgresRepositories();
        services.AddOrderCatalogClient(configuration);
        services.AddOrderKafkaMessaging(configuration);
        services.TryAddSingleton<ICheckoutTransactionFactory, MassTransitCheckoutTransactionFactory>();

        if (configuration.GetValue("OrderApi:AllowLegacyIdentityTokens", false))
        {
            var identityAddress = configuration["Identity:BaseAddress"];
            services.AddIdentityTokenVerification(options =>
            {
                if (!string.IsNullOrWhiteSpace(identityAddress)
                    && Uri.TryCreate(identityAddress, UriKind.Absolute, out var uri))
                {
                    options.BaseAddress = uri;
                }

                configuration.GetSection("Identity:Token").Bind(options);
            });
        }
        else
        {
            var authority = configuration["Keycloak:Authority"] ?? string.Empty;
            var audience = configuration["Keycloak:OrderAudience"] ?? "order-api";
            var allowLoopbackHttp = configuration.GetValue("OrderApi:AllowLoopbackHttp", false);
            services.AddKeycloakTokenVerification(authority, audience, allowLoopbackHttp);
        }

        services.AddOrderApiTransport();
        services.AddProductsFlowWebHardening(configuration);

        services.AddProductsFlowWebObservability(
            configuration,
            serviceName: "order-api",
            activitySourceNames:
            [
                "ProductsFlow.Order.Sagas",
                "ProductsFlow.Order.Kafka"
            ],
            meterNames:
            [
                OrderApplicationMetrics.MeterName,
                OrderKafkaDiagnostics.SourceName
            ]);

        services.AddHealthChecks()
            .AddCheck<OrderPostgresReadinessHealthCheck>("order-postgres", tags: [GetReadinessEndpoint.ReadyTag]);

        return services;
    }

    /// <summary>
    /// Регистрирует транспортный слой Order API: аутентификацию Bearer JWT, JSON <c>snake_case</c>,
    /// обработчики ошибок и авто-сканирование модульных <see cref="IEndpoint"/> через <c>Scrutor</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> равен <c>null</c>.</exception>
    public static IServiceCollection AddOrderApiTransport(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddRouting();
        services.AddAuthentication("Bearer")
            .AddScheme<AuthenticationSchemeOptions, OrderBearerHandler>("Bearer", _ =>
            {
            });
        services.AddAuthorization();

        services.TryAddSingleton<OrderHttpResults>();
        services.TryAddSingleton<OrderActorAccessor>();
        services.AddGrpc();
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
    /// <param name="app">Собранное веб-приложение Order API.</param>
    /// <returns>То же приложение для запуска хоста.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="app"/> равен <c>null</c>.</exception>
    public static WebApplication MapOrderApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseMiddleware<RequestContextMiddleware>();
        app.UseMiddleware<OrderExceptionMiddleware>();
        app.UseProductsFlowWebHardening();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();

        var endpoints = app.Services.GetServices<IEndpoint>();
        foreach (var endpoint in endpoints)
        {
            endpoint.MapEndpoint(app);
        }

        app.MapGrpcService<OrderCustomerGrpcService>();

        if (app.Services.GetService<IServiceProviderIsService>()?.IsService(
                typeof(OpenTelemetry.Metrics.MeterProvider)) == true)
        {
            app.MapProductsFlowMetrics();
        }

        return app;
    }
}
