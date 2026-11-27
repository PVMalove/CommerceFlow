using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ProductsFlow.Support.Storage.Audio;

/// <summary>
/// Порт приватного S3/MinIO хранилища голосовых оригиналов Support.
/// </summary>
public interface ISupportAudioStorage
{
    /// <summary>
    /// Идемпотентно создаёт бакет и правило хранения оригиналов (1 день для префикса <c>intakes/</c>).
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task PrepareAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет аудиопоток по ключу <paramref name="key"/>.
    /// </summary>
    /// <param name="key">Ключ объекта в бакете.</param>
    /// <param name="audio">Поток аудиоданных.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task PutAsync(string key, Stream audio, CancellationToken cancellationToken = default);

    /// <summary>
    /// Загружает сохранённый аудиофайл по ключу <paramref name="key"/>.
    /// </summary>
    /// <param name="key">Ключ объекта в бакете.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Ответ S3 с потоком данных.</returns>
    Task<GetObjectResponse> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет аудиофайл по ключу <paramref name="key"/>.
    /// </summary>
    /// <param name="key">Ключ объекта в бакете.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task DeleteAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>
/// Порт HTTP-клиента сервиса распознавания речи Python Whisper.
/// </summary>
public interface ISupportWhisperClient
{
    /// <summary>
    /// Отправляет аудиопоток в Python Whisper и возвращает распознанный текст либо <c>null</c> при <c>422</c>.
    /// </summary>
    /// <param name="audio">Поток аудиозаписи.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Распознанный текст либо <c>null</c>, если речь не распознана.</returns>
    Task<string?> TranscribeAsync(Stream audio, CancellationToken cancellationToken = default);
}

/// <summary>
/// Реализация <see cref="ISupportAudioStorage"/> поверх <see cref="IAmazonS3"/> (MinIO / AWS S3).
/// </summary>
/// <param name="s3">Клиент S3.</param>
/// <param name="options">Параметры аудиохранилища.</param>
/// <param name="logger">Структурированный журнал аудиоадаптера.</param>
public sealed class S3SupportAudioStorage(
    IAmazonS3 s3,
    IOptions<SupportAudioOptions> options,
    ILogger<S3SupportAudioStorage> logger) : ISupportAudioStorage
{
    private const string RetentionRuleId = "productsflow-support-voice-retention";

    /// <inheritdoc />
    public async Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        var bucket = options.Value.BucketName;
        try
        {
            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, cancellationToken);
            SupportAudioLog.BucketCreated(logger, bucket);
        }
        catch (AmazonS3Exception exception) when (exception.ErrorCode == "BucketAlreadyOwnedByYou")
        {
            // Бакет уже создан ранее.
        }

        List<LifecycleRule> rules;
        try
        {
            var existing = await s3.GetLifecycleConfigurationAsync(bucket, cancellationToken);
            rules = existing.Configuration?.Rules ?? [];
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound
                                                  && exception.ErrorCode == "NoSuchLifecycleConfiguration")
        {
            rules = [];
        }

        if (rules.Any(rule => rule.Id == RetentionRuleId))
        {
            return;
        }

        rules.Add(new LifecycleRule
        {
            Id = RetentionRuleId,
            Status = LifecycleRuleStatus.Enabled,
            Filter = new LifecycleFilter { Prefix = "intakes/" },
            Expiration = new LifecycleRuleExpiration { Days = 1 }
        });

        await s3.PutLifecycleConfigurationAsync(new PutLifecycleConfigurationRequest
        {
            BucketName = bucket,
            Configuration = new LifecycleConfiguration { Rules = rules }
        }, cancellationToken);

        SupportAudioLog.RetentionRuleConfigured(logger, bucket, RetentionRuleId);
    }

    /// <inheritdoc />
    public async Task PutAsync(string key, Stream audio, CancellationToken cancellationToken = default)
    {
        await s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = options.Value.BucketName,
            Key = key,
            InputStream = audio,
            AutoCloseStream = false,
            ContentType = "application/octet-stream"
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<GetObjectResponse> GetAsync(string key, CancellationToken cancellationToken = default) =>
        s3.GetObjectAsync(options.Value.BucketName, key, cancellationToken);

    /// <inheritdoc />
    public Task DeleteAsync(string key, CancellationToken cancellationToken = default) =>
        s3.DeleteObjectAsync(options.Value.BucketName, key, cancellationToken);
}

/// <summary>
/// HTTP-клиент сервиса расшифровки речи Python Whisper (<c>POST /transcribe</c>).
/// </summary>
/// <param name="client">Типизированный HTTP-клиент Whisper.</param>
/// <param name="logger">Структурированный журнал.</param>
public sealed class HttpSupportWhisperClient(
    HttpClient client,
    ILogger<HttpSupportWhisperClient> logger) : ISupportWhisperClient
{
    /// <inheritdoc />
    public async Task<string?> TranscribeAsync(Stream audio, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audio);

        using var content = new StreamContent(audio);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await client.PostAsync("/transcribe", content, cancellationToken);
        if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            SupportAudioLog.WhisperUnprocessableAudio(logger);
            return null;
        }

        response.EnsureSuccessStatusCode();
        var transcript = await response.Content.ReadFromJsonAsync<WhisperTranscript>(cancellationToken);
        return transcript?.Text?.Trim();
    }

    private sealed record WhisperTranscript(string? Text);
}

/// <summary>
/// Структурированные журналы адаптера аудио и Whisper через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class SupportAudioLog
{
    [LoggerMessage(EventId = 7301, Level = LogLevel.Information, Message = "Created Support S3 audio bucket {BucketName}")]
    internal static partial void BucketCreated(ILogger logger, string bucketName);

    [LoggerMessage(EventId = 7302, Level = LogLevel.Information, Message = "Configured lifecycle retention rule {RuleId} on bucket {BucketName}")]
    internal static partial void RetentionRuleConfigured(ILogger logger, string bucketName, string ruleId);

    [LoggerMessage(EventId = 7303, Level = LogLevel.Warning, Message = "Whisper returned 422 UnprocessableEntity for Support audio stream")]
    internal static partial void WhisperUnprocessableAudio(ILogger logger);
}
