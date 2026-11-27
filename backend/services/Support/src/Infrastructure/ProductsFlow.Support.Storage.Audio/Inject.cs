using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ProductsFlow.Support.Storage.Audio;

/// <summary>
/// Параметры приватного объектного хранилища аудиозаписей Support (MinIO/S3) и сервиса расшифровки Whisper.
/// </summary>
public sealed class SupportAudioOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "SupportAudio";

    /// <summary>
    /// Базовый адрес S3/MinIO-хранилища.
    /// </summary>
    [Required]
    public string Endpoint { get; set; } = "http://localhost:9000";

    /// <summary>
    /// Имя приватного бакета для голосовых оригиналов Support.
    /// </summary>
    [Required]
    public string BucketName { get; set; } = "support-audio";

    /// <summary>
    /// Максимальный допустимый размер загружаемого аудиофайла в байтах (по умолчанию 10 МБ).
    /// </summary>
    [Range(1024, 52_428_800)]
    public int MaxBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>
    /// Базовый адрес Python Whisper HTTP-сервиса расшифровки речи.
    /// </summary>
    [Required]
    public string WhisperBaseAddress { get; set; } = "http://localhost:8090";

    /// <summary>
    /// Таймаут HTTP-запроса расшифровки Whisper в секундах.
    /// </summary>
    [Range(5, 300)]
    public int WhisperTimeoutSeconds { get; set; } = 150;
}

/// <summary>
/// Модульная регистрация узкого адаптера аудиохранилища <c>ProductsFlow.Support.Storage.Audio</c>.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует параметры MinIO/S3 аудиохранилища и типизированный HTTP-клиент Python Whisper.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportAudioStorage(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<SupportAudioOptions>()
            .Bind(configuration.GetSection(SupportAudioOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var whisperAddress = configuration["SupportAudio:WhisperBaseAddress"]
            ?? configuration["Whisper:BaseAddress"]
            ?? "http://localhost:8090";
        var whisperTimeout = configuration.GetValue("SupportAudio:WhisperTimeoutSeconds", 150);

        services.AddHttpClient<ISupportWhisperClient, HttpSupportWhisperClient>(client =>
        {
            client.BaseAddress = new Uri(whisperAddress);
            client.Timeout = TimeSpan.FromSeconds(whisperTimeout);
            client.MaxResponseContentBufferSize = 64 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        });

        return services;
    }
}
