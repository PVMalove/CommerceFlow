using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Observability.Core;

/// <summary>
/// Параметры наблюдаемости (OpenTelemetry Traces / Metrics / Logs и Graceful Shutdown) для всех хостов платформы ProductsFlow.
/// </summary>
public sealed class ProductsFlowObservabilityOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "Observability";

    /// <summary>
    /// Адрес OpenTelemetry Collector (OTLP gRPC, например <c>http://otel-collector:4317</c>).
    /// Если не задан (и не установлена переменная <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>), OTLP-экспортёр не подключается,
    /// чтобы локальный запуск и unit-тесты работали без коллектора и без сетевых ошибок.
    /// </summary>
    public Uri? OtlpEndpoint
    {
        get;
        set;
    }

    /// <summary>
    /// Версия сервиса для атрибута ресурса <c>service.version</c>.
    /// </summary>
    [Required]
    public string ServiceVersion
    {
        get;
        set;
    } = "1.0.0";

    /// <summary>
    /// Включает локальный scrape-эндпоинт Prometheus (<c>GET /metrics</c>) в веб-хостах.
    /// </summary>
    public bool PrometheusEnabled
    {
        get;
        set;
    } = true;

    /// <summary>
    /// Окно плавного завершения <c>HostOptions.ShutdownTimeout</c> в секундах.
    /// Должно быть строго меньше <c>terminationGracePeriodSeconds - preStopSleepSeconds</c> в Kubernetes
    /// (формула: <c>preStop 5s + ShutdownTimeout 20s + буфер 5s = 30s</c>).
    /// </summary>
    [Range(1, 120)]
    public int ShutdownTimeoutSeconds
    {
        get;
        set;
    } = 20;

    /// <summary>
    /// Интервал периодического экспорта метрик по OTLP в миллисекундах.
    /// </summary>
    [Range(1000, 300000)]
    public int MetricExportIntervalMilliseconds
    {
        get;
        set;
    } = 15_000;

    /// <summary>
    /// Включает структурированный вывод логов в формате JSON в <c>stdout</c> для всех контейнеров Kubernetes
    /// (работает даже при отключённом OTLP-коллекторе). По умолчанию <c>true</c>.
    /// </summary>
    public bool UseJsonConsoleLogging
    {
        get;
        set;
    } = true;
}
