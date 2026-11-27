using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Support.Application.Realtime;

namespace ProductsFlow.Support.Realtime.Redis;

/// <summary>
/// Параметры Redis Pub/Sub (WebSocket-уведомления доски) и Redis Streams (очередь расшифровки голоса).
/// </summary>
public sealed class SupportRedisOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "SupportRedis";

    /// <summary>
    /// Строка подключения Redis (<c>StackExchange.Redis</c>).
    /// </summary>
    [Required]
    public string ConnectionString { get; set; } = "localhost:6379";

    /// <summary>
    /// Имя Pub/Sub-канала уведомлений об изменении доски обращений.
    /// </summary>
    [Required]
    public string BoardChannel { get; set; } = "productsflow:support:board";

    /// <summary>
    /// Имя ключа Redis Stream для ускорения очереди голосовой расшифровки.
    /// </summary>
    [Required]
    public string VoiceStreamKey { get; set; } = "productsflow:support:voice";
}

/// <summary>
/// Модульная регистрация узкого адаптера реального времени <c>ProductsFlow.Support.Realtime.Redis</c>.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует параметры, транспорт Redis Streams/PubSub, зонд готовности и сигналы доски Support.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportRedisRealtime(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<SupportRedisOptions>()
            .Bind(configuration.GetSection(SupportRedisOptions.SectionName))
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.ConnectionString))
                {
                    options.ConnectionString = configuration["Redis:Connection"] ?? "localhost:6379";
                }
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton<StackExchangeSupportRedisTransport>();
        services.TryAddSingleton<ISupportRedisTransport>(sp => sp.GetRequiredService<StackExchangeSupportRedisTransport>());
        services.TryAddSingleton<ISupportRedisReadinessProbe>(sp => sp.GetRequiredService<StackExchangeSupportRedisTransport>());
        services.TryAddSingleton<ISupportBoardSignals, RedisSupportBoardSignals>();

        return services;
    }
}
