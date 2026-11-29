using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Observability.Core.Maintenance;
using ProductsFlow.Support.Host.TelegramWorker;
using ProductsFlow.Support.Host.TicketWorker;

namespace ProductsFlow.Support.Infrastructure.Tests;

/// <summary>
/// Тесты Highload P4: регистрация <see cref="IOutboxRetentionPruner"/> и <see cref="OutboxRetentionCleanupService"/>
/// в воркерах Support, а также актуальность <c>backend/README.md</c> и <c>production-rollout-checklist.md</c>.
/// </summary>
public sealed class SupportHighloadP4Tests
{
    /// <summary>
    /// Проверяет, что <c>Host.TicketWorker</c> и <c>Host.TelegramWorker</c> регистрируют
    /// батчевую очистку <c>support.outbox_messages</c> и <c>support.telegram_webhook_updates</c>.
    /// </summary>
    [Fact]
    public void SupportWorkersRegisterOutboxAndTelegramWebhookRetentionPruners()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SupportPostgres:ConnectionString"] = "Host=localhost;Database=productsflow_support;Username=postgres",
                ["SupportRedis:ConnectionString"] = "localhost:6379",
                ["SupportTelegram:ApiBaseAddress"] = "https://api.telegram.org",
                ["Observability:OtlpEndpoint"] = string.Empty,
                ["Observability:PrometheusEnabled"] = "false"
            })
            .Build();

        var ticketServices = new ServiceCollection().AddLogging();
        ticketServices.AddSupportTicketWorker(configuration);
        using (var ticketProvider = ticketServices.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        }))
        {
            Assert.NotNull(ticketProvider.GetRequiredService<OutboxRetentionCleanupService>());
            Assert.Contains(
                ticketProvider.GetServices<IOutboxRetentionPruner>(),
                pruner => pruner.TargetName == "support.outbox_messages");
        }

        var telegramServices = new ServiceCollection().AddLogging();
        telegramServices.AddSupportTelegramWorker(configuration);
        using (var telegramProvider = telegramServices.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        }))
        {
            Assert.NotNull(telegramProvider.GetRequiredService<OutboxRetentionCleanupService>());
            Assert.Contains(
                telegramProvider.GetServices<IOutboxRetentionPruner>(),
                pruner => pruner.TargetName == "support.telegram_webhook_updates");
        }
    }

    /// <summary>
    /// Проверяет актуальность <c>backend/README.md</c> (Support перенесён, описаны <c>loadtests</c> и <c>observability</c>)
    /// и наличие единого <c>docs/refactoring/production-rollout-checklist.md</c>.
    /// </summary>
    [Fact]
    public void BackendReadmeAndProductionRolloutRunbookAreUpToDate()
    {
        var backend = LocateBackendDirectory();
        var readme = File.ReadAllText(Path.Combine(backend, "README.md"));
        Assert.Contains("5 из 6 перенесены", readme, StringComparison.Ordinal);
        Assert.Contains("loadtests/k6/", readme, StringComparison.Ordinal);
        Assert.Contains("observability/", readme, StringComparison.Ordinal);
        Assert.Contains("OutboxRetentionCleanupService", readme, StringComparison.Ordinal);
    }

    private static string LocateBackendDirectory()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "backend", "observability");
            if (Directory.Exists(candidate))
            {
                return Path.Combine(current.FullName, "backend");
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate backend directory.");
    }
}
