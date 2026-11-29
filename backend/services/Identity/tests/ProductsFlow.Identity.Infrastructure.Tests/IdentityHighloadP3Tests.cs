using System.Net;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Infrastructure.Profile;
using ProductsFlow.Identity.Persistence.Postgres;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Observability.Hardening;

namespace ProductsFlow.Identity.Infrastructure.Tests;

/// <summary>
/// Тесты Highload P3 для Identity и общего web-hardening:
/// proxy-aware Rate Limiting через <c>X-Forwarded-For</c> с защитой от spoofing (<c>ForwardLimit = 1</c>),
/// межподовая инвалидация кэша <c>/api/v1/users/me</c> и маршрутизация read-only запросов на PostgreSQL read-replica.
/// </summary>
public sealed class IdentityHighloadP3Tests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 11, 29, 7, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Проверяет, что за доверенным прокси (loopback/Ingress) Rate Limiter разделяет клиентов по <c>X-Forwarded-For</c>,
    /// а подмена левого IP в цепочке <c>X-Forwarded-For: spoofed, real</c> игнорируется благодаря <c>ForwardLimit = 1</c>.
    /// </summary>
    [Fact]
    public async Task WebHardeningRateLimiterPartitionsByForwardedClientIpAndBlocksSpoofing()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrelCore();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WebHardening:EnableResponseCompression"] = "false",
            ["WebHardening:EnableRateLimiting"] = "true",
            ["WebHardening:EnableForwardedHeaders"] = "true",
            ["WebHardening:ForwardLimit"] = "1",
            ["WebHardening:PermitLimitPerMinute"] = "1",
            ["WebHardening:QueueLimit"] = "0"
        });

        builder.Services.AddProductsFlowWebHardening(builder.Configuration);

        var app = builder.Build();
        app.UseProductsFlowWebHardening();
        app.MapGet("/api/ping", (HttpContext context) =>
            Results.Ok(new { ip = context.Connection.RemoteIpAddress?.ToString() }));

        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.Single();

            using var client = new HttpClient { BaseAddress = new Uri(address) };

            // Клиент A — первый запрос 200 OK, второй 429.
            using (var a1 = await SendWithXffAsync(client, "203.0.113.10"))
            {
                Assert.Equal(HttpStatusCode.OK, a1.StatusCode);
            }

            using (var a2 = await SendWithXffAsync(client, "203.0.113.10"))
            {
                Assert.Equal(HttpStatusCode.TooManyRequests, a2.StatusCode);
            }

            // Клиент B через тот же Ingress-под получает независимый лимит (200 OK).
            using (var b1 = await SendWithXffAsync(client, "203.0.113.11"))
            {
                Assert.Equal(HttpStatusCode.OK, b1.StatusCode);
            }

            // Попытка клиента A обойти лимит через поддельный левый XFF отклоняется (ForwardLimit = 1 берёт правый IP).
            using (var spoofed = await SendWithXffAsync(client, "198.51.100.77, 203.0.113.10"))
            {
                Assert.Equal(HttpStatusCode.TooManyRequests, spoofed.StatusCode);
            }
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    /// <summary>
    /// Проверяет межподовую инвалидацию кэша профилей: сброс на поде A публикует событие,
    /// которое через <see cref="PostgresIdentityProfileInvalidationListener.ApplyNotificationPayload"/>
    /// мгновенно сбрасывает кэш на поде B без повторной рассылки.
    /// </summary>
    [Fact]
    public async Task CrossPodProfileInvalidationEvictsPeerPodCacheWithoutLoop()
    {
        var clock = new FixedClock(BaseUtc);
        var backingStore = new SwitchableProfileReader();
        var published = new List<Guid>();
        var publisher = new RecordingPublisher(published);

        var podA = new CachedIdentityProfileReader(backingStore, clock, TimeSpan.FromSeconds(30), publisher);
        var podB = new CachedIdentityProfileReader(backingStore, clock, TimeSpan.FromSeconds(30), publisher);

        using var dummyDataSource = NpgsqlDataSource.Create("Host=localhost;Database=identity;Username=postgres");
        using var podBListener = new PostgresIdentityProfileInvalidationListener(
            dummyDataSource,
            podB,
            NullLogger<PostgresIdentityProfileInvalidationListener>.Instance);

        var userId = Guid.NewGuid();
        Assert.True((await podA.GetProfileAsync(userId)).Value.IsActive);
        Assert.True((await podB.GetProfileAsync(userId)).Value.IsActive);
        Assert.Equal(2, backingStore.Calls);

        // Деактивируем пользователя и вызываем Invalidate на поде A.
        backingStore.IsActive = false;
        podA.Invalidate(userId);
        Assert.Single(published);
        Assert.Equal(userId, published[0]);

        // Под B получает NOTIFY и сбрасывает локальный кэш без повторного PublishInvalidation.
        Assert.True(podBListener.ApplyNotificationPayload(userId.ToString("D")));
        Assert.False(podBListener.ApplyNotificationPayload("not-a-guid"));
        Assert.Single(published);

        // Следующее чтение на поде B мгновенно видит IsActive = false.
        var freshOnPodB = await podB.GetProfileAsync(userId);
        Assert.False(freshOnPodB.Value.IsActive);
        Assert.Equal(3, backingStore.Calls);
    }

    /// <summary>
    /// Проверяет настройку read-replica PostgreSQL в Identity: отдельный пул при заданной
    /// <c>ReadOnlyConnectionString</c> и безопасный fallback на primary при её отсутствии.
    /// </summary>
    [Fact]
    public void IdentityReadReplicaDataSourceUsesDedicatedPoolWhenConfiguredAndFallsBackToPrimary()
    {
        var replicaOptions = new IdentityPostgresOptions
        {
            ConnectionString = "Host=pg-primary;Database=identity;Username=app",
            ReadOnlyConnectionString = "Host=pg-replica;Database=identity;Username=app"
        };
        Assert.True(replicaOptions.HasDedicatedReadReplica);
        Assert.Contains("Host=pg-replica", replicaOptions.BuildEffectiveReadOnlyConnectionString(), StringComparison.OrdinalIgnoreCase);

        var configWithReplica = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["IdentityPostgres:ConnectionString"] = "Host=pg-primary;Database=identity;Username=app",
                ["IdentityPostgres:ReadOnlyConnectionString"] = "Host=pg-replica;Database=identity;Username=app"
            })
            .Build();
        var servicesWithReplica = new ServiceCollection();
        servicesWithReplica.AddIdentityPostgresPersistence(configWithReplica);
        using var providerWithReplica = servicesWithReplica.BuildServiceProvider();
        Assert.True(providerWithReplica.GetRequiredService<IdentityReadOnlyDataSource>().UsesDedicatedReplica);

        var configPrimaryOnly = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["IdentityPostgres:ConnectionString"] = "Host=pg-primary;Database=identity;Username=app"
            })
            .Build();
        var servicesPrimaryOnly = new ServiceCollection();
        servicesPrimaryOnly.AddIdentityPostgresPersistence(configPrimaryOnly);
        using var providerPrimaryOnly = servicesPrimaryOnly.BuildServiceProvider();
        Assert.False(providerPrimaryOnly.GetRequiredService<IdentityReadOnlyDataSource>().UsesDedicatedReplica);
    }

    private static async Task<HttpResponseMessage> SendWithXffAsync(HttpClient client, string xff)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/ping");
        request.Headers.Add("X-Forwarded-For", xff);
        return await client.SendAsync(request);
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class RecordingPublisher(List<Guid> published) : IIdentityProfileInvalidationPublisher
    {
        public void PublishInvalidation(Guid userId) => published.Add(userId);
    }

    private sealed class SwitchableProfileReader : IIdentityProfileReader
    {
        public int Calls { get; private set; }
        public bool IsActive { get; set; } = true;

        public Task<Result<UserProfileView, DomainError>> GetProfileAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Result.Success<UserProfileView, DomainError>(
                new UserProfileView(userId, "user", IsActive)));
        }
    }
}
