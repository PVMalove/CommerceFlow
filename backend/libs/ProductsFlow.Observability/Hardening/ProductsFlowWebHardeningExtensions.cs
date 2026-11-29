using System.IO.Compression;
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ProductsFlow.Observability.Hardening;

/// <summary>
/// Единое подключение Brotli/Gzip сжатия ответов и глобального Rate Limiting
/// для всех веб-хостов <c>Host.Api</c> платформы ProductsFlow.
/// </summary>
public static class ProductsFlowWebHardeningExtensions
{
    private static readonly string[] CompressibleMimeTypes =
    [
        "application/json",
        "application/problem+json",
        "text/plain",
        "text/css",
        "application/javascript",
        "image/svg+xml"
    ];

    /// <summary>
    /// Регистрирует <see cref="ProductsFlowWebHardeningOptions"/>, сжатие ответов (Brotli + Gzip)
    /// и per-IP Rate Limiter с исключением инфраструктурных путей <c>/health/*</c> и <c>/metrics</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей веб-хоста.</param>
    /// <param name="configuration">Опциональная конфигурация хоста (секция <c>WebHardening</c>).</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddProductsFlowWebHardening(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new ProductsFlowWebHardeningOptions();
        if (configuration is not null)
        {
            configuration.GetSection(ProductsFlowWebHardeningOptions.SectionName).Bind(options);
            services.AddOptions<ProductsFlowWebHardeningOptions>()
                .Bind(configuration.GetSection(ProductsFlowWebHardeningOptions.SectionName))
                .ValidateDataAnnotations()
                .ValidateOnStart();
        }
        else
        {
            services.AddOptions<ProductsFlowWebHardeningOptions>();
        }

        if (options.EnableForwardedHeaders)
        {
            services.Configure<ForwardedHeadersOptions>(forwarded =>
            {
                forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                forwarded.ForwardLimit = options.ForwardLimit;
                forwarded.KnownIPNetworks.Clear();
                forwarded.KnownProxies.Clear();

                foreach (var entry in options.KnownProxyNetworks ?? [])
                {
                    if (string.IsNullOrWhiteSpace(entry))
                    {
                        continue;
                    }

                    var trimmed = entry.Trim();
                    if (System.Net.IPNetwork.TryParse(trimmed, out var network))
                    {
                        forwarded.KnownIPNetworks.Add(network);
                    }
                    else if (IPAddress.TryParse(trimmed, out var address))
                    {
                        forwarded.KnownProxies.Add(address);
                    }
                }
            });
        }

        if (options.EnableResponseCompression)
        {
            services.AddResponseCompression(compression =>
            {
                compression.EnableForHttps = true;
                compression.Providers.Add<BrotliCompressionProvider>();
                compression.Providers.Add<GzipCompressionProvider>();
                compression.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(CompressibleMimeTypes);
            });
            services.Configure<BrotliCompressionProviderOptions>(brotli =>
                brotli.Level = CompressionLevel.Fastest);
            services.Configure<GzipCompressionProviderOptions>(gzip =>
                gzip.Level = CompressionLevel.Fastest);
        }

        if (options.EnableRateLimiting)
        {
            services.AddRateLimiter(limiter =>
            {
                limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                limiter.OnRejected = static async (context, cancellationToken) =>
                {
                    context.HttpContext.Response.Headers.RetryAfter = "60";
                    context.HttpContext.Response.ContentType = "application/problem+json";
                    await context.HttpContext.Response.WriteAsync(
                        """{"type":"https://httpstatuses.com/429","title":"Too Many Requests","status":429,"code":"rate_limit_exceeded","detail":"Rate limit exceeded. Retry later."}""",
                        cancellationToken);
                };

                limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
                    CreateFixedWindowPartition(
                        httpContext,
                        options,
                        policyPrefix: "global",
                        limitSelector: live => live.PermitLimitPerMinute,
                        bypassInfrastructure: true));

                limiter.AddPolicy(ProductsFlowRateLimitPolicies.StrictWrite, httpContext =>
                    CreateFixedWindowPartition(
                        httpContext,
                        options,
                        policyPrefix: ProductsFlowRateLimitPolicies.StrictWrite,
                        limitSelector: live => live.StrictWritePermitLimitPerMinute,
                        bypassInfrastructure: false));

                limiter.AddPolicy(ProductsFlowRateLimitPolicies.Search, httpContext =>
                    CreateFixedWindowPartition(
                        httpContext,
                        options,
                        policyPrefix: ProductsFlowRateLimitPolicies.Search,
                        limitSelector: live => live.SearchPermitLimitPerMinute,
                        bypassInfrastructure: false));

                limiter.AddPolicy(ProductsFlowRateLimitPolicies.Upload, httpContext =>
                    CreateFixedWindowPartition(
                        httpContext,
                        options,
                        policyPrefix: ProductsFlowRateLimitPolicies.Upload,
                        limitSelector: live => live.UploadPermitLimitPerMinute,
                        bypassInfrastructure: false));

                limiter.AddPolicy(ProductsFlowRateLimitPolicies.Webhook, httpContext =>
                    CreateFixedWindowPartition(
                        httpContext,
                        options,
                        policyPrefix: ProductsFlowRateLimitPolicies.Webhook,
                        limitSelector: live => live.WebhookPermitLimitPerMinute,
                        bypassInfrastructure: false));
            });
        }

        return services;
    }

    private static RateLimitPartition<string> CreateFixedWindowPartition(
        HttpContext httpContext,
        ProductsFlowWebHardeningOptions fallbackOptions,
        string policyPrefix,
        Func<ProductsFlowWebHardeningOptions, int> limitSelector,
        bool bypassInfrastructure)
    {
        if (bypassInfrastructure && Inject.IsInfrastructureNoisePath(httpContext.Request.Path))
        {
            return RateLimitPartition.GetNoLimiter("infrastructure");
        }

        var liveOptions = httpContext.RequestServices
            .GetService<IOptionsMonitor<ProductsFlowWebHardeningOptions>>()?.CurrentValue ?? fallbackOptions;
        if (!liveOptions.EnableRateLimiting)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var key = $"{policyPrefix}:{ip}";
        return RateLimitPartition.GetFixedWindowLimiter(
            key,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, limitSelector(liveOptions)),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = liveOptions.QueueLimit,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true
            });
    }

    /// <summary>
    /// Включает middleware <c>ForwardedHeaders</c> (до Rate Limiting), сжатия ответов и Rate Limiting,
    /// если соответствующие сервисы зарегистрированы в DI.
    /// </summary>
    /// <param name="app">Собранное веб-приложение.</param>
    /// <returns>То же приложение для цепочки вызовов.</returns>
    public static WebApplication UseProductsFlowWebHardening(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var hardeningOptions = app.Services.GetService<IOptions<ProductsFlowWebHardeningOptions>>()?.Value;
        if (hardeningOptions is null || hardeningOptions.EnableForwardedHeaders)
        {
            app.UseForwardedHeaders();
        }

        var serviceLookup = app.Services.GetService<IServiceProviderIsService>();
        if (serviceLookup?.IsService(typeof(IResponseCompressionProvider)) == true)
        {
            app.UseResponseCompression();
        }

        if (app.Services.GetService<IOptions<RateLimiterOptions>>()?.Value.GlobalLimiter is not null)
        {
            app.UseRateLimiter();
        }

        return app;
    }
}
