using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Kernel.Platform.Resilience;

namespace ProductsFlow.Support.IdentityClient;

/// <summary>
/// Параметры HTTP-клиента сервиса Identity для проверки ролей и токенов пользователей Support.
/// </summary>
public sealed class SupportIdentityOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "SupportIdentity";

    /// <summary>
    /// Базовый URI сервиса Identity.
    /// </summary>
    [Required]
    public string BaseAddress { get; set; } = "https://identity.productsflow.local";

    /// <summary>
    /// Таймаут обращений к Identity в секундах.
    /// </summary>
    [Range(1, 60)]
    public int TimeoutSeconds { get; set; } = 5;
}

/// <summary>
/// Модульная регистрация узкого адаптера Identity <c>ProductsFlow.Support.IdentityClient</c>.
/// Используется только веб-хостом <c>Host.Api</c>; фоновые воркеры изолированы от HTTP Identity.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует параметры и HTTP-клиент сервиса Identity.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportIdentityClient(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<SupportIdentityOptions>()
            .Bind(configuration.GetSection(SupportIdentityOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var identityCircuitBreaker = new ProductsFlowCircuitBreaker("support-identity-client");
        services.AddHttpClient("SupportIdentity")
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            })
            .AddHttpMessageHandler(() => new ProductsFlowHttpResilienceHandler(
                identityCircuitBreaker,
                new ProductsFlowHttpResilienceOptions { MaxRetries = 2, RetryOnlyIdempotentMethods = true }));
        return services;
    }
}
