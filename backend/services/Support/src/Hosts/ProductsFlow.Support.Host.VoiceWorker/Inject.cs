using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Observability.Core;
using ProductsFlow.Support.Application;
using ProductsFlow.Support.Persistence.Postgres;
using ProductsFlow.Support.Realtime.Redis;
using ProductsFlow.Support.Storage.Audio;
using StackExchange.Redis;

namespace ProductsFlow.Support.Host.VoiceWorker;

/// <summary>
/// Параметры воркера голосовой расшифровки Support (Redis Streams + MinIO/S3 + Python Whisper HTTP).
/// </summary>
public sealed class SupportVoiceWorkerOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "SupportVoiceWorker";

    /// <summary>
    /// Включает фоновый цикл обработки голосовых заявок.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Таймаут запроса расшифровки в Python Whisper в секундах.
    /// </summary>
    [Range(5, 300)]
    public int TranscriptionTimeoutSeconds { get; set; } = 90;

    /// <summary>
    /// Интервал опроса Redis Stream в миллисекундах.
    /// </summary>
    [Range(250, 60_000)]
    public int PollIntervalMs { get; set; } = 2000;

    /// <summary>
    /// Интервал резервного сканирования PostgreSQL на случай недоступности Redis Streams в секундах.
    /// </summary>
    [Range(1, 300)]
    public int FallbackScanIntervalSeconds { get; set; } = 10;
}

/// <summary>
/// Порт процессора одной голосовой заявки (чтение из MinIO/S3, вызов Whisper, фиксация текста в PostgreSQL).
/// </summary>
public interface ISupportVoiceJobProcessor
{
    /// <summary>
    /// Возвращает идентификаторы голосовых заявок, готовых к резервной обработке из PostgreSQL.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Список идентификаторов заявок.</returns>
    Task<IReadOnlyList<Guid>> ReadDueAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Выполняет расшифровку одной голосовой заявки.
    /// </summary>
    /// <param name="intakeId">Идентификатор голосовой заявки.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task ProcessAsync(Guid intakeId, CancellationToken cancellationToken = default);
}

internal sealed class NoOpSupportVoiceJobProcessor : ISupportVoiceJobProcessor
{
    public Task<IReadOnlyList<Guid>> ReadDueAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);

    public Task ProcessAsync(Guid intakeId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

/// <summary>
/// OpenTelemetry-метрики хоста <c>ProductsFlow.Support.Host.VoiceWorker</c>.
/// </summary>
public sealed class SupportVoiceWorkerMetrics : IDisposable
{
    /// <summary>
    /// Имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Support.VoiceWorker";

    private readonly Meter meter;
    private readonly Counter<long> jobsProcessed;
    private readonly Histogram<double> jobDurationMs;

    /// <summary>
    /// Инициализирует счётчик и гистограмму обработки голосовых заявок.
    /// </summary>
    public SupportVoiceWorkerMetrics()
    {
        this.meter = new Meter(MeterName, "1.0.0");
        this.jobsProcessed = this.meter.CreateCounter<long>(
            "support.voice.jobs",
            "{job}",
            "Количество обработанных голосовых заявок Support по исходам.");
        this.jobDurationMs = this.meter.CreateHistogram<double>(
            "support.voice.duration_ms",
            "ms",
            "Длительность обработки голосовой заявки Support в миллисекундах.");
    }

    /// <summary>
    /// Фиксирует завершение обработки одной голосовой заявки.
    /// </summary>
    /// <param name="outcome">Исход (<c>success</c> или <c>error</c>).</param>
    /// <param name="elapsedMs">Длительность в миллисекундах.</param>
    public void Record(string outcome, double elapsedMs)
    {
        var tags = new TagList { { "outcome", outcome } };
        this.jobsProcessed.Add(1, tags);
        this.jobDurationMs.Record(elapsedMs, tags);
    }

    /// <inheritdoc />
    public void Dispose() => this.meter.Dispose();
}

/// <summary>
/// Структурированные журналы <c>ProductsFlow.Support.Host.VoiceWorker</c> через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class SupportVoiceWorkerLog
{
    [LoggerMessage(EventId = 7611, Level = LogLevel.Warning, Message = "Support VoiceWorker Redis Stream read failed; falling back to PostgreSQL scan")]
    internal static partial void RedisReadFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 7612, Level = LogLevel.Warning, Message = "Support VoiceWorker cycle failed; retrying on next tick")]
    internal static partial void CycleFailed(ILogger logger, Exception exception);
}

/// <summary>
/// Фоновый воркер голосовой расшифровки: читает сигналы ускорения из Redis Streams
/// и периодически добирает просроченные заявки из PostgreSQL, дедуплицируя идентификаторы.
/// </summary>
/// <param name="scopes">Фабрика DI-областей для изоляции транзакций на каждую заявку.</param>
/// <param name="redis">Транспорт Redis Streams.</param>
/// <param name="optionsMonitor">Динамические параметры воркера.</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="metrics">Метрики воркера.</param>
/// <param name="logger">Структурированный журнал.</param>
public sealed class SupportVoiceTranscriptionService(
    IServiceScopeFactory scopes,
    ISupportRedisTransport redis,
    IOptionsMonitor<SupportVoiceWorkerOptions> optionsMonitor,
    TimeProvider clock,
    SupportVoiceWorkerMetrics metrics,
    ILogger<SupportVoiceTranscriptionService> logger) : BackgroundService
{
    private DateTimeOffset nextFallbackScan = DateTimeOffset.MinValue;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.PollIntervalMs), clock);
        do
        {
            if (!optionsMonitor.CurrentValue.Enabled)
            {
                continue;
            }

            try
            {
                await RunCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                SupportVoiceWorkerLog.CycleFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task<int> RunCycleAsync(CancellationToken cancellationToken = default)
    {
        var signalled = await ReadRedisSignalsSafeAsync();
        IReadOnlyList<Guid> due = [];
        var now = clock.GetUtcNow();
        if (now >= this.nextFallbackScan)
        {
            await using var scanScope = scopes.CreateAsyncScope();
            due = await scanScope.ServiceProvider
                .GetRequiredService<ISupportVoiceJobProcessor>()
                .ReadDueAsync(cancellationToken);
            this.nextFallbackScan = now.AddSeconds(optionsMonitor.CurrentValue.FallbackScanIntervalSeconds);
        }

        var processed = 0;
        foreach (var intakeId in signalled.Concat(due).Distinct())
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                await using var jobScope = scopes.CreateAsyncScope();
                await jobScope.ServiceProvider
                    .GetRequiredService<ISupportVoiceJobProcessor>()
                    .ProcessAsync(intakeId, cancellationToken);
                metrics.Record("success", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                processed++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                metrics.Record("error", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                throw;
            }
        }

        return processed;
    }

    private async Task<IReadOnlyList<Guid>> ReadRedisSignalsSafeAsync()
    {
        try
        {
            return await redis.ReadVoiceAsync();
        }
        catch (RedisException exception)
        {
            SupportVoiceWorkerLog.RedisReadFailed(logger, exception);
            return [];
        }
    }
}

/// <summary>
/// Модульная регистрация хоста <c>ProductsFlow.Support.Host.VoiceWorker</c> (независимо масштабируемый воркер
/// голосовой расшифровки и очистки аудио, изолированный от Telegram Bot API и HTTP-клиента Identity).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует граф зависимостей воркера голосовой расшифровки Support.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportVoiceWorker(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<SupportVoiceWorkerOptions>()
            .Bind(configuration.GetSection(SupportVoiceWorkerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSupportApplication();
        services.AddSupportPostgresPersistence(configuration);
        services.AddSupportAudioStorage(configuration);
        services.AddSupportRedisRealtime(configuration);
        services.TryAddScoped<ISupportVoiceJobProcessor, NoOpSupportVoiceJobProcessor>();
        services.TryAddSingleton<SupportVoiceWorkerMetrics>();
        services.TryAddSingleton<SupportVoiceTranscriptionService>();
        services.AddHostedService(sp => sp.GetRequiredService<SupportVoiceTranscriptionService>());

        services.AddProductsFlowObservability(
            configuration,
            serviceName: "support-voice-worker",
            meterNames: [SupportVoiceWorkerMetrics.MeterName]);

        return services;
    }
}
