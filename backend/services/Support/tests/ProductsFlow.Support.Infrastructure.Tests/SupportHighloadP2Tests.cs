using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Support.Host.TelegramWorker;
using ProductsFlow.Support.Infrastructure.Persistence;
using ProductsFlow.Support.Persistence.Postgres;
using ProductsFlow.Support.Telegram;

namespace ProductsFlow.Support.Infrastructure.Tests;

/// <summary>
/// Тесты Highload P2: явные пулы соединений PostgreSQL/MongoDB, горизонтально масштабируемый Telegram Webhook,
/// Multi-AZ <c>topologySpreadConstraints</c> во всех Helm-деплойментах и наличие k6 SLO-гейта в CI.
/// </summary>
public sealed class SupportHighloadP2Tests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 11, 28, 6, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Проверяет, что <see cref="SupportPostgresOptions"/> проставляет пул и таймаут команд,
    /// но не перезаписывает значения, явно заданные в строке подключения.
    /// </summary>
    [Fact]
    public void PostgresEffectiveConnectionStringAppliesPoolDefaultsWithoutOverridingExplicitValues()
    {
        var defaults = new SupportPostgresOptions
        {
            ConnectionString = "Host=localhost;Database=support;Username=app"
        }.BuildEffectiveConnectionString();
        Assert.Contains("Maximum Pool Size=100", defaults, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Minimum Pool Size=5", defaults, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Command Timeout=30", defaults, StringComparison.OrdinalIgnoreCase);

        var explicitPool = new SupportPostgresOptions
        {
            ConnectionString = "Host=localhost;Database=support;Username=app;Maximum Pool Size=20"
        }.BuildEffectiveConnectionString();
        Assert.Contains("Maximum Pool Size=20", explicitPool, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Проверяет Webhook-консьюмер: успешная обработка помечает обновление выполненным,
    /// сбой обработчика откладывает обновление с backoff и увеличенным счётчиком попыток.
    /// </summary>
    [Fact]
    public async Task WebhookConsumerProcessesBatchAndReschedulesFailures()
    {
        var store = new FakeWebhookStore(
        [
            new ClaimedTelegramWebhookUpdate(10, "{\"update_id\":10}", Guid.NewGuid(), 0),
            new ClaimedTelegramWebhookUpdate(11, "{\"update_id\":11}", Guid.NewGuid(), 1)
        ]);
        var handler = new ThrowingOnSecondHandler();
        var services = new ServiceCollection();
        services.AddScoped<ISupportTelegramUpdateHandler>(_ => handler);
        await using var provider = services.BuildServiceProvider();
        using var metrics = new SupportTelegramWorkerMetrics();

        var consumer = new SupportTelegramWebhookConsumerService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            store,
            new StaticMonitor(new SupportTelegramWorkerOptions { DeliveryMode = "Webhook" }),
            new FixedClock(BaseUtc),
            metrics,
            NullLogger<SupportTelegramWebhookConsumerService>.Instance);

        var processed = await consumer.ProcessBatchAsync();

        Assert.Equal(1, processed);
        Assert.Equal([10L], store.Processed);
        Assert.Single(store.Rescheduled);
        Assert.Equal(11, store.Rescheduled[0].UpdateId);
        Assert.Equal(2, store.Rescheduled[0].Attempts);
        Assert.True(store.Rescheduled[0].NextAvailableAt > BaseUtc);
    }

    /// <summary>
    /// Проверяет режимы доставки: <c>Webhook</c> по умолчанию, <c>Polling</c> отключает webhook-режим.
    /// </summary>
    [Fact]
    public void TelegramDeliveryModeDefaultsToWebhookAndSupportsPolling()
    {
        Assert.True(new SupportTelegramWorkerOptions().IsWebhookMode);
        Assert.False(new SupportTelegramWorkerOptions { DeliveryMode = "Polling" }.IsWebhookMode);
    }

    /// <summary>
    /// Проверяет, что таблица <c>support.telegram_webhook_updates</c> и её частичный индекс
    /// описаны в модели <c>SupportDbContext</c> и EF-миграции без расхождений со снапшотом,
    /// а runtime-хранилище <see cref="PostgresSupportTelegramWebhookStore"/> не выполняет ленивый DDL.
    /// </summary>
    [Fact]
    public void TelegramWebhookUpdatesTableIsManagedByEfMigrationWithoutRuntimeDdl()
    {
        using var context = new SupportDbContextFactory().CreateDbContext([]);

        Assert.False(context.Database.HasPendingModelChanges());

        var entity = context.Model.FindEntityType(typeof(TelegramWebhookUpdateRow));
        Assert.NotNull(entity);
        Assert.Equal("telegram_webhook_updates", entity.GetTableName());
        Assert.Equal("support", entity.GetSchema());

        var updateId = entity.FindProperty(nameof(TelegramWebhookUpdateRow.UpdateId));
        Assert.NotNull(updateId);
        Assert.Equal("update_id", updateId.GetColumnName());
        Assert.Equal(ValueGenerated.Never, updateId.ValueGenerated);

        var payload = entity.FindProperty(nameof(TelegramWebhookUpdateRow.Payload));
        Assert.NotNull(payload);
        Assert.Equal("payload", payload.GetColumnName());
        Assert.Equal("jsonb", payload.GetColumnType());

        var attempts = entity.FindProperty(nameof(TelegramWebhookUpdateRow.Attempts));
        Assert.NotNull(attempts);
        Assert.Equal("attempts", attempts.GetColumnName());
        Assert.Equal(0, attempts.GetDefaultValue());

        var dueIndex = Assert.Single(entity.GetIndexes());
        Assert.Equal("ix_telegram_webhook_updates_due", dueIndex.GetDatabaseName());
        Assert.Equal("processed_at IS NULL", dueIndex.GetFilter());
        Assert.Equal(
            [nameof(TelegramWebhookUpdateRow.AvailableAt), nameof(TelegramWebhookUpdateRow.UpdateId)],
            dueIndex.Properties.Select(property => property.Name).ToArray());

        var migrationsAssembly = context.GetService<IMigrationsAssembly>();
        Assert.Contains(
            migrationsAssembly.Migrations.Keys,
            id => id.EndsWith("_SupportTelegramWebhookUpdates", StringComparison.Ordinal));

        var storeSource = File.ReadAllText(Path.Combine(
            LocateBackendDirectory(),
            "services",
            "Support",
            "src",
            "Infrastructure",
            "ProductsFlow.Support.Persistence.Postgres",
            "SupportTelegramWebhookStore.cs"));
        Assert.DoesNotContain("CREATE TABLE", storeSource, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE INDEX", storeSource, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Проверяет, что все Helm-деплойменты всех 5 сервисов содержат Multi-AZ <c>topologySpreadConstraints</c>,
    /// а в каждом Jenkinsfile есть k6 SLO-гейт со сценарием нагрузочного теста.
    /// </summary>
    [Fact]
    public void AllHelmDeploymentsSpreadAcrossZonesAndJenkinsfilesHaveK6Gate()
    {
        var backend = LocateBackendDirectory();
        string[] services = ["Catalog", "Identity", "Order", "Inventory", "Support"];
        var checkedDeployments = 0;

        foreach (var service in services)
        {
            var chartTemplates = Directory.GetDirectories(Path.Combine(backend, "services", service, "helm"))
                .Select(chart => Path.Combine(chart, "templates"))
                .Single(Directory.Exists);

            foreach (var deployment in Directory.GetFiles(chartTemplates, "deployment-*.yaml"))
            {
                var yaml = File.ReadAllText(deployment);
                Assert.True(
                    yaml.Contains("topologySpreadConstraints:", StringComparison.Ordinal)
                    && yaml.Contains("topology.kubernetes.io/zone", StringComparison.Ordinal),
                    $"{service}: {Path.GetFileName(deployment)} must define zone topologySpreadConstraints.");
                checkedDeployments++;
            }

            var jenkinsfile = File.ReadAllText(Path.Combine(backend, "services", service, "ci", "Jenkinsfile"));
            Assert.Contains("Load Test (k6 SLO gate)", jenkinsfile, StringComparison.Ordinal);
            Assert.Contains("RUN_LOAD_TESTS", jenkinsfile, StringComparison.Ordinal);
            Assert.True(
                File.Exists(Path.Combine(backend, "loadtests", "k6", $"{service.ToLowerInvariant()}.js")),
                $"Missing k6 scenario for {service}.");
        }

        Assert.Equal(19, checkedDeployments);
    }

    private static string LocateBackendDirectory()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "backend", "loadtests");
            if (Directory.Exists(candidate))
            {
                return Path.Combine(current.FullName, "backend");
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate backend directory.");
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class StaticMonitor(SupportTelegramWorkerOptions value) : IOptionsMonitor<SupportTelegramWorkerOptions>
    {
        public SupportTelegramWorkerOptions CurrentValue => value;
        public SupportTelegramWorkerOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<SupportTelegramWorkerOptions, string?> listener) => null;
    }

    private sealed class ThrowingOnSecondHandler : ISupportTelegramUpdateHandler
    {
        public Task HandleUpdateAsync(TelegramBotUpdate update, CancellationToken cancellationToken = default) =>
            update.UpdateId == 11
                ? throw new InvalidOperationException("boom")
                : Task.CompletedTask;
    }

    private sealed class FakeWebhookStore(IReadOnlyList<ClaimedTelegramWebhookUpdate> batch) : ISupportTelegramWebhookStore
    {
        public List<long> Processed { get; } = [];
        public List<(long UpdateId, int Attempts, DateTimeOffset NextAvailableAt)> Rescheduled { get; } = [];

        public Task<bool> EnqueueAsync(long updateId, string payloadJson, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<IReadOnlyList<ClaimedTelegramWebhookUpdate>> ClaimBatchAsync(int batchSize, CancellationToken cancellationToken = default) =>
            Task.FromResult(batch);

        public Task MarkProcessedAsync(long updateId, Guid leaseId, CancellationToken cancellationToken = default)
        {
            Processed.Add(updateId);
            return Task.CompletedTask;
        }

        public Task RescheduleAsync(long updateId, Guid leaseId, int attempts, DateTimeOffset nextAvailableAt, CancellationToken cancellationToken = default)
        {
            Rescheduled.Add((updateId, attempts, nextAvailableAt));
            return Task.CompletedTask;
        }
    }
}
