using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Infrastructure.Auth;
using ProductsFlow.Storefront.Infrastructure.Grpc;
using ProductsFlow.Storefront.Infrastructure.Redis;
using StackExchange.Redis;

namespace ProductsFlow.Storefront.Infrastructure;

/// <summary>
/// Модульная регистрация инфраструктурного слоя BFF: пулированные HTTP/2 gRPC-клиенты,
/// Keycloak OIDC + Token Exchange V2 и Redis (шифрованные Web-сессии и fail-open публичный кэш).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует все инфраструктурные адаптеры BFF.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddBffInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<BffGrpcClientOptions>()
            .Bind(configuration.GetSection(BffGrpcClientOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<BffKeycloakOptions>()
            .Bind(configuration.GetSection(BffKeycloakOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<BffRedisOptions>()
            .Bind(configuration.GetSection(BffRedisOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<BffGrpcChannelFactory>();
        services.TryAddSingleton<IBffCatalogClient, GrpcBffCatalogClient>();
        services.TryAddSingleton<IBffOrderClient, GrpcBffOrderClient>();
        services.TryAddSingleton<IBffIdentityClient, GrpcBffIdentityClient>();

        services.AddHttpClient(KeycloakBffTokenExchangeClient.HttpClientName);
        services.AddHttpClient(KeycloakWebOidcClient.HttpClientName);
        services.TryAddSingleton<IBffTokenExchangeClient, KeycloakBffTokenExchangeClient>();
        services.TryAddSingleton<IBffOidcClient, KeycloakWebOidcClient>();

        services.TryAddSingleton<BffSessionCipher>();
        services.TryAddSingleton<IConnectionMultiplexer>(provider =>
        {
            var redisOptions = provider.GetRequiredService<IOptions<BffRedisOptions>>().Value;
            var config = ConfigurationOptions.Parse(redisOptions.ConnectionString);
            config.AbortOnConnectFail = false;
            config.SyncTimeout = redisOptions.OperationTimeoutMs;
            config.AsyncTimeout = redisOptions.OperationTimeoutMs;
            config.ConnectTimeout = Math.Max(500, redisOptions.OperationTimeoutMs);
            return ConnectionMultiplexer.Connect(config);
        });
        services.TryAddSingleton<IBffSessionStore, RedisBffSessionStore>();
        services.TryAddSingleton<IBffPublicCache, RedisBffPublicCache>();

        return services;
    }
}
