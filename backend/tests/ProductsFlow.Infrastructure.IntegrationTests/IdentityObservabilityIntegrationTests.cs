using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using ProductsFlow.Identity.Host.Api;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Identity.Host.OutboxWorker;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Infrastructure.Observability;
using ProductsFlow.Identity.Infrastructure.Reactivation;
using ProductsFlow.Identity.Infrastructure.Reconciliation;
using ProductsFlow.Identity.Infrastructure.Transactions;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>Проверяет наблюдаемость, SLO-метрики, probes, X-Request-ID и отсутствие зависимости ASP.NET Core у Identity Worker.</summary>
public sealed class IdentityObservabilityIntegrationTests
{
    /// <summary>Хост Identity Worker собирается на чистом dotnet/runtime без ссылок на Microsoft.AspNetCore.*.</summary>
    [Fact]
    public void IdentityWorkerAssemblyHasNoAspNetCoreDependency()
    {
        var references = typeof(ProductsFlow.Identity.Host.OutboxWorker.Inject).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, assembly =>
            assembly.Name is not null && assembly.Name.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>API публикует /health/live, /health/ready, X-Request-ID и Prometheus /metrics с актуальными SLO-метриками очередей.</summary>
    [Fact]
    public async Task ApiExposesHealthProbesCorrelationHeaderAndPrometheusSloMetricsAsync()
    {
        await using var pg = TestInfrastructure.PostgreSql("identity");
        await pg.StartAsync();
        await using var source = NpgsqlDataSource.Create(pg.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);

        var admin = await CreateUserAsync(source, "obs-admin@example.test", Role.Admin);
        var deactUser = await CreateUserAsync(source, "obs-deact@example.test");
        var reactUser = await CreateUserAsync(source, "obs-react@example.test");
        var recUser = await CreateUserAsync(source, "obs-rec@example.test");

        // 1 pending reactivation (complete deactivation first so only reactUser is in queue during AcknowledgeAsync)
        await IdentityKeycloakRevocationFixture.LinkAsync(source, reactUser);
        var completedDeact = (await new IdentityDeactivationService(source).RequestAsync(reactUser, admin)).Value;
        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        Assert.True(await new CatalogBarrierConfirmationHandler(source, proof)
            .ApplyConfirmationAsync(Confirmed(proof, reactUser, completedDeact)));
        await Task.Delay(5);
        Assert.True(await IdentityKeycloakRevocationFixture.AcknowledgeAsync(source));
        Assert.True((await new IdentityReactivationService(source).RequestAsync(reactUser, admin)).IsSuccess);

        // 1 pending reconciliation
        Assert.True((await new IdentityKeycloakReconciliationService(source).RequestAsync(recUser, admin)).IsSuccess);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration["ConnectionStrings:Identity"] = pg.GetConnectionString();
        builder.Configuration["Keycloak:Authority"] = "https://sso.example.test/realms/productsflow";
        builder.Configuration["Observability:PrometheusEnabled"] = "true";
        builder.Services.AddIdentityApi(builder.Configuration);
        await using var app = builder.Build();
        app.MapIdentityApi();
        await app.StartAsync();

        // 1 pending deactivation recorded after MeterProvider started so Prometheus exports the counter too
        Assert.True((await app.Services.GetRequiredService<IdentityDeactivationService>().RequestAsync(deactUser, admin)).IsSuccess);

        var sampler = app.Services.GetRequiredService<IdentitySloMetricsSampler>();
        var snapshot = await sampler.SampleOnceAsync();
        Assert.Equal(1L, snapshot.PendingDeactivations);
        Assert.Equal(1L, snapshot.PendingReactivations);
        Assert.Equal(1L, snapshot.PendingReconciliations);
        Assert.True(snapshot.UnpublishedOutboxMessages >= 4L);
        Assert.True(snapshot.OldestPendingDeactivationAgeSeconds >= 0d);
        Assert.True(snapshot.OldestPendingReactivationAgeSeconds >= 0d);
        Assert.True(snapshot.OldestUnpublishedOutboxAgeSeconds >= 0d);

        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var liveRequest = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        liveRequest.Headers.Add("X-Request-ID", "req-identity-obs-123");
        using var live = await http.SendAsync(liveRequest);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("req-identity-obs-123", Assert.Single(live.Headers.GetValues("X-Request-ID")));

        using var ready = await http.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        using var metricsResponse = await http.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metricsResponse.StatusCode);
        var metricsText = await metricsResponse.Content.ReadAsStringAsync();
        Assert.Contains("identity_deactivation_pending_count", metricsText, StringComparison.Ordinal);
        Assert.Contains("identity_deactivation_oldest_pending_age_seconds", metricsText, StringComparison.Ordinal);
        Assert.Contains("identity_reactivation_pending_count", metricsText, StringComparison.Ordinal);
        Assert.Contains("identity_reconciliation_pending_count", metricsText, StringComparison.Ordinal);
        Assert.Contains("identity_outbox_unpublished_count", metricsText, StringComparison.Ordinal);
        Assert.Contains("identity_deactivation_requests", metricsText, StringComparison.Ordinal);

        await app.StopAsync();
    }

    /// <summary>Счётчики и гистограммы OpenTelemetry фиксируют фазы деактивации и операции Keycloak.</summary>
    [Fact]
    public async Task LifecycleTelemetryRecordsCountersAndPhaseDurationHistogramsAsync()
    {
        var recordedInstruments = new ConcurrentBag<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == IdentityLifecycleTelemetry.MeterName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, _, _) => recordedInstruments.Add(instrument.Name));
        listener.SetMeasurementEventCallback<double>((instrument, _, _, _) => recordedInstruments.Add(instrument.Name));
        listener.Start();

        await using var pg = TestInfrastructure.PostgreSql();
        await pg.StartAsync();
        await using var source = NpgsqlDataSource.Create(pg.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);
        var admin = await CreateUserAsync(source, "tel-admin@example.test", Role.Admin);
        var user = await CreateUserAsync(source, "tel-user@example.test");
        await IdentityKeycloakRevocationFixture.LinkAsync(source, user);

        var op = (await new IdentityDeactivationService(source).RequestAsync(user, admin)).Value;
        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        Assert.True(await new CatalogBarrierConfirmationHandler(source, proof)
            .ApplyConfirmationAsync(Confirmed(proof, user, op)));
        await Task.Delay(5);
        Assert.True(await IdentityKeycloakRevocationFixture.AcknowledgeAsync(source));

        Assert.Contains("identity.deactivation.requests", recordedInstruments);
        Assert.Contains("identity.deactivation.phase.duration", recordedInstruments);
        Assert.Contains("identity.keycloak.operations", recordedInstruments);
        Assert.Contains("identity.keycloak.operation.duration", recordedInstruments);
    }

    private static async Task<Guid> CreateUserAsync(NpgsqlDataSource source, string email, Role role = Role.User)
    {
        var user = User.Register(Email.Create(email).Value, "test-hash");
        if (role != Role.User)
        {
            Assert.True(user.ChangeRole(role).IsSuccess);
        }

        await using var unit = await PostgresIdentityUnitOfWork.BeginAsync(source);
        await unit.Users.AddAsync(user);
        await unit.CommitAsync();
        return user.Id;
    }

    private static IncomingEvent Confirmed(OwnerBarrierProof proof, Guid user, Guid operation) => new(
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            user_id = user, operation_id = operation, identity_version = 42, proof = proof.Sign(user, operation, 42)
        }), "22", OwnerBarrierProof.EventType, OwnerBarrierProof.ConfirmationQueue, new Dictionary<string, string>());
}
