using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace ProductsFlow.Observability.Core;

/// <summary>
/// Единая регистрация OpenTelemetry (Traces, Metrics, Structured Logs) и Graceful Shutdown
/// для всех чистых worker/job-хостов (<c>dotnet/runtime:10.0</c>, без зависимости от <c>Microsoft.AspNetCore.App</c>).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает OpenTelemetry (Runtime + HttpClient + пользовательские <c>Meter</c>/<c>ActivitySource</c>),
    /// условный OTLP gRPC экспорт и согласованный <c>HostOptions.ShutdownTimeout</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей хоста.</param>
    /// <param name="configuration">Конфигурация хоста (секции <c>Observability</c> и <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>).</param>
    /// <param name="serviceName">Каноническое имя сервиса в телеметрии (например, <c>catalog-api</c>, <c>catalog-readmodel-worker</c>).</param>
    /// <param name="meterNames">Имена пользовательских <c>System.Diagnostics.Metrics.Meter</c> для подписки.</param>
    /// <param name="activitySourceNames">Имена пользовательских <c>System.Diagnostics.ActivitySource</c> для трассировки.</param>
    /// <param name="configureTracing">Опциональное расширение конвейера трассировки (например, ASP.NET Core в веб-хосте).</param>
    /// <param name="configureMetrics">Опциональное расширение конвейера метрик (например, Prometheus exporter в веб-хосте).</param>
    /// <returns>Строитель <see cref="OpenTelemetryBuilder"/> для дополнительных расширений.</returns>
    public static OpenTelemetryBuilder AddProductsFlowObservability(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName,
        IReadOnlyCollection<string>? meterNames = null,
        IReadOnlyCollection<string>? activitySourceNames = null,
        Action<TracerProviderBuilder>? configureTracing = null,
        Action<MeterProviderBuilder>? configureMetrics = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        var options = new ProductsFlowObservabilityOptions();
        configuration.GetSection(ProductsFlowObservabilityOptions.SectionName).Bind(options);

        services.AddOptions<ProductsFlowObservabilityOptions>()
            .BindConfiguration(ProductsFlowObservabilityOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.Configure<HostOptions>(hostOptions =>
        {
            hostOptions.ShutdownTimeout = TimeSpan.FromSeconds(options.ShutdownTimeoutSeconds);
        });

        var otlpEndpoint = ResolveOtlpEndpoint(configuration, options);
        var serviceVersion = string.IsNullOrWhiteSpace(options.ServiceVersion) ? "1.0.0" : options.ServiceVersion;

        var otelBuilder = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(
                serviceName: serviceName,
                serviceVersion: serviceVersion,
                serviceInstanceId: Environment.MachineName))
            .WithTracing(tracing =>
            {
                tracing.AddHttpClientInstrumentation(http =>
                {
                    http.RecordException = true;
                });

                if (activitySourceNames is not null)
                {
                    foreach (var sourceName in activitySourceNames)
                    {
                        if (!string.IsNullOrWhiteSpace(sourceName))
                        {
                            tracing.AddSource(sourceName);
                        }
                    }
                }

                configureTracing?.Invoke(tracing);

                if (otlpEndpoint is not null)
                {
                    tracing.AddOtlpExporter(exporter =>
                    {
                        exporter.Endpoint = otlpEndpoint;
                        exporter.Protocol = OtlpExportProtocol.Grpc;
                    });
                }
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddRuntimeInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddMeter("ProductsFlow.Http.Resilience")
                    .AddMeter("ProductsFlow.Outbox.Retention");

                if (meterNames is not null)
                {
                    foreach (var meterName in meterNames)
                    {
                        if (!string.IsNullOrWhiteSpace(meterName))
                        {
                            metrics.AddMeter(meterName);
                        }
                    }
                }

                configureMetrics?.Invoke(metrics);

                if (otlpEndpoint is not null)
                {
                    metrics.AddOtlpExporter((exporter, readerOptions) =>
                    {
                        exporter.Endpoint = otlpEndpoint;
                        exporter.Protocol = OtlpExportProtocol.Grpc;
                        readerOptions.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds =
                            options.MetricExportIntervalMilliseconds;
                    });
                }
            });

        if (options.UseJsonConsoleLogging)
        {
            services.AddLogging(logging =>
            {
                logging.AddJsonConsole(console =>
                {
                    console.IncludeScopes = true;
                    console.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
                    console.UseUtcTimestamp = true;
                });
            });
        }

        if (otlpEndpoint is not null)
        {
            services.AddLogging(logging =>
            {
                logging.AddOpenTelemetry(otelLogs =>
                {
                    otelLogs.IncludeFormattedMessage = true;
                    otelLogs.IncludeScopes = true;
                    otelLogs.ParseStateValues = true;
                    otelLogs.AddOtlpExporter(exporter =>
                    {
                        exporter.Endpoint = otlpEndpoint;
                        exporter.Protocol = OtlpExportProtocol.Grpc;
                    });
                });
            });
        }

        return otelBuilder;
    }

    /// <summary>
    /// Определяет адрес OTLP-коллектора из секции конфигурации либо стандартной переменной среды <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>.
    /// </summary>
    /// <param name="configuration">Конфигурация приложения.</param>
    /// <param name="options">Связанные параметры наблюдаемости.</param>
    /// <returns>Абсолютный URI коллектора либо <c>null</c>, если OTLP-экспорт отключён.</returns>
    public static Uri? ResolveOtlpEndpoint(IConfiguration configuration, ProductsFlowObservabilityOptions options)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(options);

        if (options.OtlpEndpoint is { IsAbsoluteUri: true } configuredUri)
        {
            return configuredUri;
        }

        var rawEnv = configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
        return Uri.TryCreate(rawEnv, UriKind.Absolute, out var envUri) ? envUri : null;
    }
}
