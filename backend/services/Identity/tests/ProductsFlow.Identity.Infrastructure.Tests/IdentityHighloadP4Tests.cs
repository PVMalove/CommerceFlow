using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Observability.Core.Maintenance;
using ProductsFlow.Observability.Hardening;

namespace ProductsFlow.Identity.Infrastructure.Tests;

/// <summary>
/// Тесты Highload P4: дифференцированные политики Rate Limiting (<c>strict-write</c>, <c>search</c>,
/// <c>upload</c>, <c>webhook</c>) и батчевый очиститель <see cref="OutboxRetentionCleanupService"/>.
/// </summary>
public sealed class IdentityHighloadP4Tests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 11, 29, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Проверяет, что дифференцированные политики Rate Limiting (<c>strict-write</c>, <c>upload</c>)
    /// применяются независимо от щедрого глобального лимита и ограничивают дорогие маршруты раньше общих GET.
    /// </summary>
    [Fact]
    public async Task DifferentiatedRateLimitPoliciesThrottleHeavyEndpointsIndependentlyFromGlobalLimit()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrelCore();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WebHardening:EnableResponseCompression"] = "false",
            ["WebHardening:EnableRateLimiting"] = "true",
            ["WebHardening:PermitLimitPerMinute"] = "10",
            ["WebHardening:StrictWritePermitLimitPerMinute"] = "1",
            ["WebHardening:UploadPermitLimitPerMinute"] = "1",
            ["WebHardening:QueueLimit"] = "0"
        });

        builder.Services.AddProductsFlowWebHardening(builder.Configuration);

        var app = builder.Build();
        app.UseProductsFlowWebHardening();
        app.MapGet("/api/public", () => Results.Ok("ok"));
        app.MapPost("/api/checkout", () => Results.Ok("ok"))
            .RequireRateLimiting(ProductsFlowRateLimitPolicies.StrictWrite);
        app.MapPost("/api/upload", () => Results.Ok("ok"))
            .RequireRateLimiting(ProductsFlowRateLimitPolicies.Upload);

        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.Single();

            using var client = new HttpClient { BaseAddress = new Uri(address) };

            // StrictWrite (лимит 1/мин): первый 200, второй сразу 429.
            using (var c1 = await client.PostAsync("/api/checkout", content: null))
            {
                Assert.Equal(HttpStatusCode.OK, c1.StatusCode);
            }

            using (var c2 = await client.PostAsync("/api/checkout", content: null))
            {
                Assert.Equal(HttpStatusCode.TooManyRequests, c2.StatusCode);
            }

            // Upload (отдельная политика, лимит 1/мин): первый 200, второй 429.
            using (var u1 = await client.PostAsync("/api/upload", content: null))
            {
                Assert.Equal(HttpStatusCode.OK, u1.StatusCode);
            }

            using (var u2 = await client.PostAsync("/api/upload", content: null))
            {
                Assert.Equal(HttpStatusCode.TooManyRequests, u2.StatusCode);
            }

            // Глобальный публичный маршрут (лимит 10/мин) остаётся доступным (200 OK).
            using (var p1 = await client.GetAsync("/api/public"))
            {
                Assert.Equal(HttpStatusCode.OK, p1.StatusCode);
            }
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    /// <summary>
    /// Проверяет <see cref="OutboxRetentionCleanupService.RunOnceAsync"/>: корректный расчёт границы
    /// <c>RetentionDays</c>, остановка при неполном пакете, ограничение <c>MaxBatchesPerRun</c> и выключение через <c>Enabled = false</c>.
    /// </summary>
    [Fact]
    public async Task OutboxRetentionCleanupServiceRespectsRetentionCutoffBatchLimitAndEnabledFlag()
    {
        var drainingPruner = new ScriptedRetentionPruner("test.draining", [100, 100, 35]);
        var cappedPruner = new ScriptedRetentionPruner("test.capped", [100, 100, 100, 100]);

        var options = new StaticMonitor(new OutboxRetentionOptions
        {
            Enabled = true,
            RetentionDays = 7,
            BatchSize = 100,
            MaxBatchesPerRun = 3
        });

        using var service = new OutboxRetentionCleanupService(
            [drainingPruner, cappedPruner],
            options,
            new FixedClock(BaseUtc),
            NullLogger<OutboxRetentionCleanupService>.Instance);

        var deleted = await service.RunOnceAsync();

        Assert.Equal(235 + 300, deleted);
        Assert.Equal(3, drainingPruner.Calls);
        Assert.Equal(3, cappedPruner.Calls);
        Assert.Equal(BaseUtc.AddDays(-7), drainingPruner.LastCutoff);

        // При Enabled = false очистка пропускается.
        options.Update(new OutboxRetentionOptions { Enabled = false });
        Assert.Equal(0, await service.RunOnceAsync());
        Assert.Equal(3, drainingPruner.Calls);
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class StaticMonitor(OutboxRetentionOptions initial) : IOptionsMonitor<OutboxRetentionOptions>
    {
        private OutboxRetentionOptions current = initial;
        public OutboxRetentionOptions CurrentValue => this.current;
        public OutboxRetentionOptions Get(string? name) => this.current;
        public IDisposable? OnChange(Action<OutboxRetentionOptions, string?> listener) => null;
        public void Update(OutboxRetentionOptions next) => this.current = next;
    }

    private sealed class ScriptedRetentionPruner(string targetName, int[] batchResults) : IOutboxRetentionPruner
    {
        private readonly Queue<int> queue = new(batchResults);

        public string TargetName => targetName;
        public int Calls { get; private set; }
        public DateTimeOffset LastCutoff { get; private set; }

        public Task<int> PruneAsync(DateTimeOffset olderThanUtc, int batchSize, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastCutoff = olderThanUtc;
            return Task.FromResult(this.queue.Count > 0 ? this.queue.Dequeue() : 0);
        }
    }
}
