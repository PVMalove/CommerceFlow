using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Kernel.Platform.Resilience;

namespace ProductsFlow.Support.Telegram;

/// <summary>
/// Параметры интеграции с Telegram Bot API (long-polling и исходящие уведомления поддержки).
/// </summary>
public sealed class SupportTelegramOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "SupportTelegram";

    /// <summary>
    /// Базовый адрес Telegram Bot API.
    /// </summary>
    [Required]
    public string ApiBaseAddress { get; set; } = "https://api.telegram.org/";

    /// <summary>
    /// Токен Telegram-бота (пустая строка отключает long-polling).
    /// </summary>
    public string BotToken { get; set; } = string.Empty;

    /// <summary>
    /// Таймаут long-polling запроса <c>getUpdates</c> в секундах.
    /// </summary>
    [Range(1, 120)]
    public int PollingTimeoutSeconds { get; set; } = 20;
}

/// <summary>
/// Модульная регистрация узкого адаптера Telegram <c>ProductsFlow.Support.Telegram</c>.
/// Используется исключительно хостом <c>Host.TelegramWorker</c> (<c>replicas: 1</c>, <c>Recreate</c>).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует параметры и типизированный HTTP-клиент <see cref="ISupportTelegramBotClient"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportTelegramClient(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<SupportTelegramOptions>()
            .Bind(configuration.GetSection(SupportTelegramOptions.SectionName))
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.BotToken))
                {
                    options.BotToken = configuration["Telegram:Token"] ?? string.Empty;
                }
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var baseAddress = configuration["SupportTelegram:ApiBaseAddress"]
            ?? configuration["Telegram:BaseAddress"]
            ?? "https://api.telegram.org/";

        var telegramCircuitBreaker = new ProductsFlowCircuitBreaker("support-telegram");

        services.AddHttpClient<ISupportTelegramBotClient, HttpSupportTelegramBotClient>(client =>
        {
            client.BaseAddress = new Uri(baseAddress);
            client.Timeout = TimeSpan.FromSeconds(35);
            client.MaxResponseContentBufferSize = 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
        .AddHttpMessageHandler(() => new ProductsFlowHttpResilienceHandler(
            telegramCircuitBreaker,
            new ProductsFlowHttpResilienceOptions { MaxRetries = 0 }));

        return services;
    }
}
