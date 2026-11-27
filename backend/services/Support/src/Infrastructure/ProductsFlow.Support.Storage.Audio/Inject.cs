using System.ComponentModel.DataAnnotations;
using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Resilience;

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
    /// Ключ доступа S3/MinIO.
    /// </summary>
    public string AccessKey { get; set; } = string.Empty;

    /// <summary>
    /// Секретный ключ S3/MinIO.
    /// </summary>
    public string SecretKey { get; set; } = string.Empty;

    /// <summary>
    /// Регион аутентификации S3/MinIO.
    /// </summary>
    public string Region { get; set; } = "us-east-1";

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
    /// Регистрирует параметры MinIO/S3 аудиохранилища, клиент <see cref="ISupportAudioStorage"/>
    /// и типизированный HTTP-клиент Python Whisper <see cref="ISupportWhisperClient"/>.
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
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.Endpoint))
                {
                    options.Endpoint = configuration["Audio:Endpoint"] ?? "http://localhost:9000";
                }

                if (string.IsNullOrWhiteSpace(options.AccessKey))
                {
                    options.AccessKey = configuration["Audio:AccessKey"] ?? string.Empty;
                }

                if (string.IsNullOrWhiteSpace(options.SecretKey))
                {
                    options.SecretKey = configuration["Audio:SecretKey"] ?? string.Empty;
                }

                if (string.IsNullOrWhiteSpace(options.Region))
                {
                    options.Region = configuration["Audio:Region"] ?? "us-east-1";
                }
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton<IAmazonS3>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<SupportAudioOptions>>().Value;
            return new AmazonS3Client(
                new BasicAWSCredentials(options.AccessKey, options.SecretKey),
                new AmazonS3Config
                {
                    ServiceURL = options.Endpoint,
                    ForcePathStyle = true,
                    AuthenticationRegion = string.IsNullOrWhiteSpace(options.Region) ? "us-east-1" : options.Region,
                    RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                    ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
                    Timeout = TimeSpan.FromSeconds(20),
                    MaxErrorRetry = 0
                });
        });

        services.TryAddSingleton<ISupportAudioStorage, S3SupportAudioStorage>();

        var whisperAddress = configuration["SupportAudio:WhisperBaseAddress"]
            ?? configuration["Whisper:BaseAddress"]
            ?? "http://localhost:8090";
        var whisperTimeout = configuration.GetValue("SupportAudio:WhisperTimeoutSeconds", 150);

        var whisperCircuitBreaker = new ProductsFlowCircuitBreaker("support-whisper");

        services.AddHttpClient<ISupportWhisperClient, HttpSupportWhisperClient>(client =>
        {
            client.BaseAddress = new Uri(whisperAddress);
            client.Timeout = TimeSpan.FromSeconds(whisperTimeout);
            client.MaxResponseContentBufferSize = 64 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
        .AddHttpMessageHandler(() => new ProductsFlowHttpResilienceHandler(
            whisperCircuitBreaker,
            new ProductsFlowHttpResilienceOptions { MaxRetries = 0 }));

        return services;
    }
}
