using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using ProductsFlow.Observability.Core;

namespace ProductsFlow.Observability;

/// <summary>
/// Регистрация OpenTelemetry для веб-хостов ASP.NET Core (<c>dotnet/aspnet:10.0</c>):
/// Traces (ASP.NET Core + Http + кастомные источники с фильтрацией шумовых <c>/health/*</c> и <c>/metrics</c>),
/// Metrics (Runtime + ASP.NET Core + кастомные <c>Meter</c> + OTLP gRPC + локальный Prometheus <c>/metrics</c>) и Structured Logs.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает полную веб-наблюдаемость (OTLP gRPC + опциональный локальный Prometheus <c>/metrics</c>) и Graceful Shutdown.
    /// </summary>
    /// <param name="services">Контейнер зависимостей веб-приложения.</param>
    /// <param name="configuration">Конфигурация хоста.</param>
    /// <param name="serviceName">Каноническое имя сервиса (например, <c>catalog-api</c>).</param>
    /// <param name="meterNames">Имена пользовательских <c>Meter</c> сервиса.</param>
    /// <param name="activitySourceNames">Имена пользовательских <c>ActivitySource</c> сервиса.</param>
    /// <returns>Строитель <see cref="OpenTelemetryBuilder"/> для дальнейшей настройки.</returns>
    public static OpenTelemetryBuilder AddProductsFlowWebObservability(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName,
        IReadOnlyCollection<string>? meterNames = null,
        IReadOnlyCollection<string>? activitySourceNames = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new ProductsFlowObservabilityOptions();
        configuration.GetSection(ProductsFlowObservabilityOptions.SectionName).Bind(options);

        return services.AddProductsFlowObservability(
            configuration,
            serviceName,
            meterNames,
            activitySourceNames,
            configureTracing: tracing =>
            {
                tracing.AddAspNetCoreInstrumentation(aspNet =>
                {
                    aspNet.RecordException = true;
                    // Не засоряем распределённую трассировку частыми зондами Kubernetes и сбором Prometheus.
                    aspNet.Filter = static httpContext => !IsInfrastructureNoisePath(httpContext.Request.Path);
                });
            },
            configureMetrics: metrics =>
            {
                metrics.AddAspNetCoreInstrumentation();
                if (options.PrometheusEnabled)
                {
                    metrics.AddPrometheusExporter();
                }
            });
    }

    /// <summary>
    /// Регистрирует кластерно-внутренний эндпоинт сбора метрик Prometheus (<c>GET /metrics</c>),
    /// если в конфигурации включён <see cref="ProductsFlowObservabilityOptions.PrometheusEnabled"/>.
    /// Эндпоинт не публикуется во внешний Ingress и доступен только внутри кластера Kubernetes.
    /// </summary>
    /// <param name="app">Собранное веб-приложение.</param>
    /// <returns>То же приложение для цепочки вызовов.</returns>
    public static WebApplication MapProductsFlowMetrics(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var options = app.Services.GetService<IOptions<ProductsFlowObservabilityOptions>>()?.Value;
        if (options is { PrometheusEnabled: true })
        {
            app.MapPrometheusScrapingEndpoint("/metrics").AllowAnonymous();
        }

        return app;
    }

    internal static bool IsInfrastructureNoisePath(PathString path) =>
        path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/metrics", StringComparison.OrdinalIgnoreCase);
}
