using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Infrastructure.Profile;
using ProductsFlow.Identity.Keycloak;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Resilience;
using ProductsFlow.Observability.Hardening;

namespace ProductsFlow.Identity.Infrastructure.Tests;

/// <summary>
/// Модульные и in-process Kestrel тесты Highload P1:
/// Circuit Breaker + Exponential Backoff (<see cref="ProductsFlowHttpResilienceHandler"/>),
/// Brotli/Gzip сжатие и per-IP Rate Limiting с исключением <c>/health/*</c>,
/// Single-Flight кэш профиля <see cref="CachedIdentityProfileReader"/> с мгновенной инвалидацией
/// и hot-reload секретов <see cref="KeycloakAccountRevoker"/>.
/// </summary>
public sealed class IdentityHighloadP1Tests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 11, 27, 18, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Проверяет повторы с backoff при временном 503, размыкание Circuit Breaker (fail-fast без вызова upstream)
    /// и восстановление через HalfOpen после паузы.
    /// </summary>
    [Fact]
    public async Task HttpResilienceHandlerRetriesTripsCircuitBreakerAndRecovers()
    {
        var clock = new AdjustableTimeProvider(BaseUtc);
        var breaker = new ProductsFlowCircuitBreaker(
            "test-upstream",
            failureThreshold: 2,
            breakDuration: TimeSpan.FromSeconds(10),
            clock: clock);
        var stub = new ScriptedHttpHandler();
        var handler = new ProductsFlowHttpResilienceHandler(
            breaker,
            new ProductsFlowHttpResilienceOptions
            {
                MaxRetries = 1,
                BaseRetryDelayMs = 1,
                MaxRetryDelayMs = 5,
                CircuitBreakerFailureThreshold = 2,
                CircuitBreakerBreakDurationSeconds = 10
            },
            clock)
        {
            InnerHandler = stub
        };

        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://upstream.example") };

        // 1. Временный 503 -> автоматический retry -> 200 OK (цепь остаётся Closed).
        stub.NextStatuses.Enqueue(HttpStatusCode.ServiceUnavailable);
        stub.NextStatuses.Enqueue(HttpStatusCode.OK);
        using var recovered = await client.GetAsync("/api/v1/users/me");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal(2, stub.Calls);
        Assert.Equal(CircuitBreakerState.Closed, breaker.State);

        // 2. Два подряд 503 (первый вызов + retry) достигают failureThreshold=2 -> цепь размыкается (Open).
        stub.NextStatuses.Enqueue(HttpStatusCode.ServiceUnavailable);
        stub.NextStatuses.Enqueue(HttpStatusCode.ServiceUnavailable);
        using var failed = await client.GetAsync("/api/v1/users/me");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal(4, stub.Calls);
        Assert.Equal(CircuitBreakerState.Open, breaker.State);

        // 3. Пока цепь Open, следующий запрос немедленно отклоняется без сетевого обращения к stub.
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/api/v1/users/me"));
        Assert.Equal(4, stub.Calls);

        // 4. После breakDuration цепь переходит в HalfOpen и на успешном ответе возвращается в Closed.
        clock.Advance(TimeSpan.FromSeconds(11));
        stub.NextStatuses.Enqueue(HttpStatusCode.OK);
        using var reopened = await client.GetAsync("/api/v1/users/me");
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        Assert.Equal(5, stub.Calls);
        Assert.Equal(CircuitBreakerState.Closed, breaker.State);
    }

    /// <summary>
    /// Проверяет Brotli/Gzip сжатие ответов и глобальный per-IP Rate Limiter (429 + Retry-After)
    /// при сохранении безлимитного доступа к <c>/health/live</c>.
    /// </summary>
    [Fact]
    public async Task WebHardeningCompressesJsonEnforcesRateLimitAndBypassesHealthProbes()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrelCore();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WebHardening:EnableResponseCompression"] = "true",
            ["WebHardening:EnableRateLimiting"] = "true",
            ["WebHardening:PermitLimitPerMinute"] = "2",
            ["WebHardening:QueueLimit"] = "0"
        });

        builder.Services.AddProductsFlowWebHardening(builder.Configuration);

        var app = builder.Build();
        app.UseProductsFlowWebHardening();
        app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
        app.MapGet("/api/test", () => Results.Ok(new
        {
            payload = new string('a', 1024)
        }));

        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.Single();

            using var rawHandler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None };
            using var client = new HttpClient(rawHandler) { BaseAddress = new Uri(address) };

            using var firstRequest = new HttpRequestMessage(HttpMethod.Get, "/api/test");
            firstRequest.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
            using var first = await client.SendAsync(firstRequest);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Contains("gzip", first.Content.Headers.ContentEncoding);

            using var second = await client.GetAsync("/api/test");
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);

            // Третий запрос в ту же минуту отклоняется с 429 Too Many Requests и Retry-After.
            using var third = await client.GetAsync("/api/test");
            Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
            Assert.Equal("60", third.Headers.RetryAfter?.Delta?.TotalSeconds.ToString());
            var body = await third.Content.ReadAsStringAsync();
            Assert.Contains("rate_limit_exceeded", body, StringComparison.Ordinal);

            // Зонд /health/live не ограничивается Rate Limiter даже после исчерпания лимита API.
            using var health = await client.GetAsync("/health/live");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    /// <summary>
    /// Проверяет кэш профиля Identity: повторные запросы обслуживаются из кэша,
    /// а вызов <see cref="IIdentityProfileCacheInvalidator.Invalidate"/> немедленно сбрасывает запись.
    /// </summary>
    [Fact]
    public async Task CachedIdentityProfileReaderCachesAndInvalidatesImmediately()
    {
        var clock = new AdjustableTimeProvider(BaseUtc);
        var inner = new CountingProfileReader();
        var cache = new CachedIdentityProfileReader(inner, clock, TimeSpan.FromSeconds(30));
        var userId = Guid.NewGuid();

        var first = await cache.GetProfileAsync(userId);
        var second = await cache.GetProfileAsync(userId);
        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.True(second.Value.IsActive);
        Assert.Equal(1, inner.Calls);

        // Имитируем деактивацию + немедленную инвалидацию кэша.
        inner.IsActive = false;
        cache.Invalidate(userId);

        var third = await cache.GetProfileAsync(userId);
        Assert.True(third.IsSuccess);
        Assert.False(third.Value.IsActive);
        Assert.Equal(2, inner.Calls);
    }

    /// <summary>
    /// Проверяет hot-reload <see cref="KeycloakRevocationOptions"/> в <see cref="KeycloakAccountRevoker"/>:
    /// смена <c>RevocationClientSecret</c> применяется без пересоздания Singleton, а пустой секрет переводит клиент в fail-closed.
    /// </summary>
    [Fact]
    public async Task KeycloakAccountRevokerAppliesLiveOptionsHotReload()
    {
        var seenSecrets = new List<string>();
        var monitor = new MutableOptionsMonitor<KeycloakRevocationOptions>(new KeycloakRevocationOptions
        {
            Authority = "https://sso.example.test/realms/productsflow",
            RevocationClientId = "identity-revocation",
            RevocationClientSecret = "secret-v1"
        });
        var factory = new SingleHandlerHttpClientFactory(new CapturingTokenHandler(seenSecrets));
        using var revoker = new KeycloakAccountRevoker(factory, monitor);

        var subject = Guid.NewGuid();
        var userId = Guid.NewGuid();
        _ = await revoker.InspectAsync("https://sso.example.test/realms/productsflow", subject, userId, CancellationToken.None);

        // Ротация секрета в реальном времени без пересоздания Singleton:
        monitor.Update(new KeycloakRevocationOptions
        {
            Authority = "https://sso.example.test/realms/productsflow",
            RevocationClientId = "identity-revocation",
            RevocationClientSecret = "secret-v2"
        });
        _ = await revoker.InspectAsync("https://sso.example.test/realms/productsflow", subject, userId, CancellationToken.None);

        Assert.Equal(["secret-v1", "secret-v2"], seenSecrets);

        // Неполная конфигурация переводит клиент в fail-closed AccessDenied без HTTP-вызова.
        monitor.Update(new KeycloakRevocationOptions
        {
            Authority = "https://sso.example.test/realms/productsflow",
            RevocationClientId = "identity-revocation",
            RevocationClientSecret = string.Empty
        });
        var (_, failure) = await revoker.InspectAsync("https://sso.example.test/realms/productsflow", subject, userId, CancellationToken.None);
        Assert.Equal(KeycloakRevocationFailure.AccessDenied, failure);
        Assert.Equal(2, seenSecrets.Count);
    }

    private sealed class AdjustableTimeProvider(DateTimeOffset current) : TimeProvider
    {
        private DateTimeOffset now = current;
        public override DateTimeOffset GetUtcNow() => this.now;
        public void Advance(TimeSpan delta) => this.now = this.now.Add(delta);
    }

    private sealed class ScriptedHttpHandler : HttpMessageHandler
    {
        public Queue<HttpStatusCode> NextStatuses { get; } = new();
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var status = NextStatuses.Count > 0 ? NextStatuses.Dequeue() : HttpStatusCode.OK;
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    private sealed class CountingProfileReader : IIdentityProfileReader
    {
        public int Calls { get; private set; }
        public bool IsActive { get; set; } = true;

        public Task<Result<UserProfileView, DomainError>> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Result.Success<UserProfileView, DomainError>(
                new UserProfileView(userId, "user", IsActive)));
        }
    }

    private sealed class MutableOptionsMonitor<T>(T initial) : IOptionsMonitor<T>
    {
        private T current = initial;
        public T CurrentValue => this.current;
        public T Get(string? name) => this.current;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
        public void Update(T next) => this.current = next;
    }

    private sealed class SingleHandlerHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class CapturingTokenHandler(List<string> seenSecrets) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var secretPart = body.Split('&').FirstOrDefault(p => p.StartsWith("client_secret=", StringComparison.Ordinal));
            if (secretPart is not null)
            {
                seenSecrets.Add(Uri.UnescapeDataString(secretPart["client_secret=".Length..]));
            }

            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
        }
    }
}
