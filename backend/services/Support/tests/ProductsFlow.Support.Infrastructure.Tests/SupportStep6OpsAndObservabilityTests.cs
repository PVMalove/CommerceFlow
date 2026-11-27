using System.Net;
using System.Net.Http.Headers;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Observability;
using ProductsFlow.Support.Api.Http;
using ProductsFlow.Support.Application;
using ProductsFlow.Support.Application.Decorators;
using ProductsFlow.Support.Application.Identity;
using ProductsFlow.Support.Application.Intakes;
using ProductsFlow.Support.Application.Realtime;
using ProductsFlow.Support.Application.Telegram;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Host.Api;
using ProductsFlow.Support.Host.Api.Endpoints.Health;
using ProductsFlow.Support.Host.TelegramWorker;
using ProductsFlow.Support.Host.TicketWorker;
using ProductsFlow.Support.Host.VoiceWorker;
using ProductsFlow.Support.Persistence.Postgres;
using ProductsFlow.Support.Realtime.Redis;

namespace ProductsFlow.Support.Infrastructure.Tests;

/// <summary>
/// Тесты Шага 6 (Observability / Prometheus, пробы <c>/health/live</c> + <c>/health/ready</c>,
/// Server GC + DATAS <c>0x4B</c>, 5 Docker targets, Kubernetes / Helm / ArgoCD / Jenkins CI)
/// для микросервиса <c>Support</c>.
/// </summary>
public sealed class SupportStep6OpsAndObservabilityTests
{
    /// <summary>
    /// Проверяет, что <c>Support.Host.Api</c> отвечает <c>200 OK</c> на <c>/health/live</c>, <c>/health/ready</c>,
    /// <c>/api/v1/support/board</c> и публикует на <c>GET /metrics</c> счётчики CQRS и всех воркеров Support.
    /// </summary>
    /// <returns>Задача проверки HTTP-проб и Prometheus scrape.</returns>
    [Fact]
    public async Task SupportApiExposesHealthProbesAndPrometheusCountersAsync()
    {
        var actor = new SupportActor(Guid.NewGuid(), IsOperator: true);
        var harness = new MinimalSupportHarness(actor);

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrelCore();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Observability:PrometheusEnabled"] = "true",
            ["Observability:OtlpEndpoint"] = string.Empty,
            ["Support:PublicOrigin"] = "https://support.productsflow.local"
        });

        builder.Services.AddSingleton<ISupportIdentity>(harness);
        builder.Services.AddSingleton<ISupportTicketStore>(harness);
        builder.Services.AddSingleton<ISupportIntake>(harness);
        builder.Services.AddSingleton<ISupportTelegramGrants>(harness);
        builder.Services.AddSingleton<ISupportBoardSignals>(harness);
        builder.Services.AddSingleton<ISupportPostgresReadinessProbe>(harness);
        builder.Services.AddSingleton<ISupportRedisReadinessProbe>(harness);
        builder.Services.AddScoped<SupportRealtime>();
        builder.Services.AddSingleton<SupportTicketWorkerMetrics>();
        builder.Services.AddSingleton<SupportVoiceWorkerMetrics>();
        builder.Services.AddSingleton<SupportTelegramWorkerMetrics>();

        builder.Services.AddSupportAllUseCases();
        builder.Services.AddSupportApiTransport();
        builder.Services.AddHealthChecks()
            .AddCheck<SupportPostgresReadinessHealthCheck>("support-postgres", tags: [GetReadinessEndpoint.ReadyTag])
            .AddCheck<SupportRedisReadinessHealthCheck>("support-redis", tags: [GetReadinessEndpoint.ReadyTag]);

        builder.Services.AddProductsFlowWebObservability(
            builder.Configuration,
            serviceName: "support-api-step6-test",
            meterNames:
            [
                SupportApplicationMetrics.MeterName,
                SupportTicketWorkerMetrics.MeterName,
                SupportVoiceWorkerMetrics.MeterName,
                SupportTelegramWorkerMetrics.MeterName
            ]);

        var app = builder.Build();
        app.MapSupportApi();
        await app.StartAsync();

        try
        {
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.Single();

            using var client = new HttpClient { BaseAddress = new Uri(address) };

            using var live = await client.GetAsync("/health/live");
            Assert.Equal(HttpStatusCode.OK, live.StatusCode);

            using var ready = await client.GetAsync("/health/ready");
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

            using var unauthBoard = await client.GetAsync("/api/v1/support/board");
            Assert.Equal(HttpStatusCode.Unauthorized, unauthBoard.StatusCode);

            using var boardRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/support/board");
            boardRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
            using var board = await client.SendAsync(boardRequest);
            Assert.Equal(HttpStatusCode.OK, board.StatusCode);

            app.Services.GetRequiredService<SupportTicketWorkerMetrics>().RecordOutboxBatch(2, 0);
            app.Services.GetRequiredService<SupportVoiceWorkerMetrics>().Record("success", 12.5);
            app.Services.GetRequiredService<SupportTelegramWorkerMetrics>().RecordUpdateProcessed();

            using var metrics = await client.GetAsync("/metrics");
            Assert.Equal(HttpStatusCode.OK, metrics.StatusCode);

            var text = await metrics.Content.ReadAsStringAsync();
            Assert.Contains("support_cqrs_requests", text, StringComparison.Ordinal);
            Assert.Contains("support_outbox_published", text, StringComparison.Ordinal);
            Assert.Contains("support_voice_jobs", text, StringComparison.Ordinal);
            Assert.Contains("support_telegram_updates", text, StringComparison.Ordinal);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    /// <summary>
    /// Проверяет <c>Dockerfile</c> Support: 5 таргетов, Server GC + DATAS, Workstation GC для мигратора,
    /// hex <c>0x4B</c> (без ошибочного <c>=75</c>) и <c>USER $APP_UID</c>.
    /// </summary>
    [Fact]
    public void SupportDockerfileEnforcesServerGcDatasHexLimitFiveTargetsAndNonRootRuntime()
    {
        var dir = LocateSupportServiceDirectory();
        var dockerfile = File.ReadAllText(Path.Combine(dir, "Dockerfile"));

        Assert.Contains("mcr.microsoft.com/dotnet/aspnet:10.0", dockerfile, StringComparison.Ordinal);
        Assert.Contains("mcr.microsoft.com/dotnet/runtime:10.0", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS api", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS migrator", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS ticket-worker", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS voice-worker", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS telegram-worker", dockerfile, StringComparison.Ordinal);

        Assert.Contains("DOTNET_gcServer=1", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_gcServer=0", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_GCDynamicAdaptationMode=1", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_GCHeapHardLimitPercent=0x4B", dockerfile, StringComparison.Ordinal);
        Assert.DoesNotContain("DOTNET_GCHeapHardLimitPercent=75", dockerfile, StringComparison.Ordinal);
        Assert.Contains("USER $APP_UID", dockerfile, StringComparison.Ordinal);
    }

    /// <summary>
    /// Проверяет K8s, Helm, ArgoCD и Jenkinsfile Support: безопасность контейнеров, <c>0x4B</c>,
    /// строго <c>replicas: 1</c> + <c>Recreate</c> для <c>telegram-worker</c>, изоляцию <c>/metrics</c>
    /// и <c>/health</c> от Ingress, PreSync мигратор и строгий <c>helm</c> gate в CI.
    /// </summary>
    [Fact]
    public void SupportK8sHelmArgoCdAndCiEnforceSecurityGcTelegramRecreateIngressIsolationAndPreSync()
    {
        var dir = LocateSupportServiceDirectory();

        string[] deployments =
        [
            Path.Combine(dir, "k8s", "deployment-api.yaml"),
            Path.Combine(dir, "k8s", "deployment-ticket-worker.yaml"),
            Path.Combine(dir, "k8s", "deployment-voice-worker.yaml"),
            Path.Combine(dir, "k8s", "deployment-telegram-worker.yaml")
        ];

        foreach (var path in deployments)
        {
            var yaml = File.ReadAllText(path);
            Assert.Contains("runAsNonRoot: true", yaml, StringComparison.Ordinal);
            Assert.Contains("readOnlyRootFilesystem: true", yaml, StringComparison.Ordinal);
            Assert.Contains("allowPrivilegeEscalation: false", yaml, StringComparison.Ordinal);
            Assert.Contains("DOTNET_GCDynamicAdaptationMode", yaml, StringComparison.Ordinal);
            Assert.Contains("\"0x4B\"", yaml, StringComparison.Ordinal);
        }

        var apiYaml = File.ReadAllText(Path.Combine(dir, "k8s", "deployment-api.yaml"));
        Assert.Contains("terminationGracePeriodSeconds: 30", apiYaml, StringComparison.Ordinal);
        Assert.Contains("sleep 5", apiYaml, StringComparison.Ordinal);
        Assert.Contains("/health/live", apiYaml, StringComparison.Ordinal);
        Assert.Contains("/health/ready", apiYaml, StringComparison.Ordinal);

        var telegramYaml = File.ReadAllText(Path.Combine(dir, "k8s", "deployment-telegram-worker.yaml"));
        Assert.Contains("replicas: 1", telegramYaml, StringComparison.Ordinal);
        Assert.Contains("type: Recreate", telegramYaml, StringComparison.Ordinal);

        var ingressActiveLines = string.Join(
            '\n',
            File.ReadAllLines(Path.Combine(dir, "k8s", "service-and-ingress.yaml"))
                .Where(line => !line.TrimStart().StartsWith('#')));
        Assert.DoesNotContain("/metrics", ingressActiveLines, StringComparison.Ordinal);
        Assert.DoesNotContain("/health", ingressActiveLines, StringComparison.Ordinal);

        var k8sMigrator = File.ReadAllText(Path.Combine(dir, "k8s", "job-migrator.yaml"));
        Assert.Contains("--migrate", k8sMigrator, StringComparison.Ordinal);
        Assert.Contains("--prepare-audio", k8sMigrator, StringComparison.Ordinal);

        var helmHelpers = File.ReadAllText(Path.Combine(dir, "helm", "support", "templates", "_helpers.tpl"));
        Assert.Contains("support.gcHeapHardLimitPercentHex", helmHelpers, StringComparison.Ordinal);
        Assert.Contains("0x%X", helmHelpers, StringComparison.Ordinal);

        var helmMigrator = File.ReadAllText(Path.Combine(dir, "helm", "support", "templates", "job-migrator.yaml"));
        Assert.Contains("argocd.argoproj.io/hook: PreSync", helmMigrator, StringComparison.Ordinal);

        string[] expectedHelmTemplates =
        [
            "_helpers.tpl",
            "deployment-api.yaml",
            "deployment-ticket-worker.yaml",
            "deployment-voice-worker.yaml",
            "deployment-telegram-worker.yaml",
            "service-api.yaml",
            "ingress.yaml",
            "hpa.yaml",
            "pdb.yaml",
            "networkpolicy.yaml",
            "job-migrator.yaml"
        ];

        foreach (var template in expectedHelmTemplates)
        {
            var templatePath = Path.Combine(dir, "helm", "support", "templates", template);
            Assert.True(File.Exists(templatePath), $"Missing Support Helm template: {template}");
        }

        var helmTelegram = File.ReadAllText(Path.Combine(dir, "helm", "support", "templates", "deployment-telegram-worker.yaml"));
        Assert.Contains("replicas: 1", helmTelegram, StringComparison.Ordinal);
        Assert.Contains("Recreate", helmTelegram, StringComparison.Ordinal);
        Assert.DoesNotContain("/metrics", File.ReadAllText(Path.Combine(dir, "helm", "support", "templates", "ingress.yaml")), StringComparison.Ordinal);

        var argoDev = File.ReadAllText(Path.Combine(dir, "helm", "argocd", "application-dev.yaml"));
        Assert.Contains("automated:", argoDev, StringComparison.Ordinal);
        Assert.Contains("prune: true", argoDev, StringComparison.Ordinal);

        var argoProd = File.ReadAllText(Path.Combine(dir, "helm", "argocd", "application-prod.yaml"));
        Assert.DoesNotContain("automated:", argoProd, StringComparison.Ordinal);

        var jenkinsfile = File.ReadAllText(Path.Combine(dir, "ci", "Jenkinsfile"));
        Assert.Contains("DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE = 'false'", jenkinsfile, StringComparison.Ordinal);
        Assert.Contains("command -v helm >/dev/null 2>&1 || {", jenkinsfile, StringComparison.Ordinal);
        Assert.Contains("support-telegram-worker", jenkinsfile, StringComparison.Ordinal);

        var readme = File.ReadAllText(Path.Combine(dir, "README.md"));
        Assert.DoesNotContain("Middle++", readme, StringComparison.OrdinalIgnoreCase);
    }

    private static string LocateSupportServiceDirectory()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "backend", "services", "Support");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate backend/services/Support.");
    }

    private sealed class MinimalSupportHarness(SupportActor actor)
        : ISupportIdentity,
          ISupportTicketStore,
          ISupportIntake,
          ISupportTelegramGrants,
          ISupportBoardSignals,
          ISupportPostgresReadinessProbe,
          ISupportRedisReadinessProbe
    {
        public Task<SupportActor?> ResolveAsync(string? token, CancellationToken cancellationToken) =>
            Task.FromResult<SupportActor?>(token == "test-token" ? actor : null);

        public Task<IReadOnlyList<SupportTicketView>> ReadBoardAsync(SupportActor currentActor, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SupportTicketView>>([]);

        public Task<TicketHistoryPage<SupportTicketView>> ReadHistoryAsync(Guid? authorId, TicketPageRequest page, CancellationToken cancellationToken) =>
            Task.FromResult(new TicketHistoryPage<SupportTicketView>([], null, null));

        public Task<TicketDetail?> ReadAsync(Guid id, SupportActor currentActor, TicketPageRequest page, CancellationToken cancellationToken) =>
            Task.FromResult<TicketDetail?>(null);

        public Task<Result<TicketDetail, DomainError>> CreateAsync(Ticket ticket, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Failure<TicketDetail, DomainError>(SupportTicketErrors.NotFound()));

        public Task<Result<SupportTicketView, DomainError>> ChangeAsync(Guid id, SupportActor currentActor, int? version, Func<Ticket, UnitResult<DomainError>> change, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Failure<SupportTicketView, DomainError>(SupportTicketErrors.NotFound()));

        public Task<SupportIntakeView?> AcceptAsync(Guid authorId, string sourceKey, string subject, string? text, Stream? audio, CancellationToken cancellationToken, long? telegramChatId = null) =>
            Task.FromResult<SupportIntakeView?>(null);

        public Task<SupportIntakeView?> ReadAsync(Guid id, Guid authorId, CancellationToken cancellationToken) =>
            Task.FromResult<SupportIntakeView?>(null);

        public Task<string?> IssueAsync(Guid authorId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("CODE");

        public Task<ISupportBoardSubscription?> SubscribeAsync() =>
            Task.FromResult<ISupportBoardSubscription?>(null);

        public Task<bool> CheckAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
