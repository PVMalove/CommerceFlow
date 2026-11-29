using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Infrastructure;
using ProductsFlow.Storefront.Infrastructure.Redis;
using ProductsFlow.TestSupport.Containers;
using StackExchange.Redis;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Интеграционные тесты Testcontainers (Redis 8.2) для <see cref="RedisBffSessionStore"/>
/// (шифрование AES-256-GCM at rest, одноразовое потребление OIDC state) и <see cref="RedisBffPublicCache"/>
/// (кэширование витрины + Single-Flight дедупликация).
/// </summary>
public sealed class StorefrontRedisIntegrationTests
{
    /// <summary>Проверяет AES-256-GCM шифрование Web-сессии в Redis, одноразовый state и Single-Flight публичный кэш.</summary>
    [Fact]
    public async Task SessionStoreEncryptsAtRestAndPublicCacheDeduplicatesConcurrentLoads()
    {
        await using var redisContainer = TestInfrastructure.Redis();
        await redisContainer.StartAsync();

        await using var multiplexer = await ConnectionMultiplexer.ConnectAsync(redisContainer.GetConnectionString());
        var options = new StaticOptionsMonitor<BffRedisOptions>(new BffRedisOptions
        {
            ConnectionString = redisContainer.GetConnectionString(),
            SessionEncryptionKey = "integration-test-aes256-key-material",
            SessionEncryptionKeyVersion = "v1"
        });
        var cipher = new BffSessionCipher(options);
        var sessionStore = new RedisBffSessionStore(multiplexer, cipher, NullLogger<RedisBffSessionStore>.Instance);

        Assert.True(await sessionStore.IsReadyAsync(CancellationToken.None));

        // 1. Одноразовый OIDC state
        var state = new BffOidcStateRecord("state-1", "nonce-1", "pkce-verifier-secret", "/checkout", DateTimeOffset.UtcNow);
        var savedState = await sessionStore.SaveOidcStateAsync(state, TimeSpan.FromMinutes(5), CancellationToken.None);
        Assert.True(savedState.IsSuccess && savedState.Value);

        var firstConsume = await sessionStore.ConsumeOidcStateAsync("state-1", CancellationToken.None);
        Assert.True(firstConsume.IsSuccess);
        Assert.Equal("pkce-verifier-secret", firstConsume.Value!.CodeVerifier);

        var secondConsume = await sessionStore.ConsumeOidcStateAsync("state-1", CancellationToken.None);
        Assert.True(secondConsume.IsSuccess);
        Assert.Null(secondConsume.Value);

        // 2. Web-сессия хранится в Redis строго в зашифрованном виде (без plaintext токенов)
        var secretAccessToken = "eyJhbGciOiJSUzI1NiJ9.super_secret_payload.sig";
        var session = new BffSessionData(
            "sess-1",
            Guid.NewGuid(),
            "csrf-1",
            secretAccessToken,
            DateTimeOffset.UtcNow.AddMinutes(3),
            "refresh-secret-1",
            "id-secret-1",
            DateTimeOffset.UtcNow);
        var savedSession = await sessionStore.SaveSessionAsync(session, TimeSpan.FromHours(1), CancellationToken.None);
        Assert.True(savedSession.IsSuccess && savedSession.Value);

        var rawRedisValue = (await multiplexer.GetDatabase().StringGetAsync("bff:web:session:v1:sess-1")).ToString();
        Assert.StartsWith("v1:", rawRedisValue, StringComparison.Ordinal);
        Assert.DoesNotContain(secretAccessToken, rawRedisValue, StringComparison.Ordinal);
        Assert.DoesNotContain("refresh-secret-1", rawRedisValue, StringComparison.Ordinal);

        var loadedSession = await sessionStore.GetSessionAsync("sess-1", CancellationToken.None);
        Assert.True(loadedSession.IsSuccess);
        Assert.Equal(secretAccessToken, loadedSession.Value!.AccessToken);

        // 3. Публичный кэш с Single-Flight дедупликацией
        var publicCache = new RedisBffPublicCache(multiplexer, NullLogger<RedisBffPublicCache>.Instance);
        var factoryCalls = 0;
        var tasks = Enumerable.Range(0, 6)
            .Select(_ => publicCache.GetOrCreateAsync(
                "bff:pub:test:key",
                async ct =>
                {
                    Interlocked.Increment(ref factoryCalls);
                    await Task.Delay(40, ct);
                    return (BffOutcome<string>.Success("cached-catalog-page"), (TimeSpan?)TimeSpan.FromSeconds(30));
                },
                CancellationToken.None))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.Equal("cached-catalog-page", r.Value));
        Assert.Equal(1, factoryCalls);

        // Повторное чтение берёт значение напрямую из Redis без вызова фабрики.
        var cachedHit = await publicCache.GetOrCreateAsync(
            "bff:pub:test:key",
            _ =>
            {
                Interlocked.Increment(ref factoryCalls);
                return Task.FromResult((BffOutcome<string>.Success("miss"), (TimeSpan?)TimeSpan.FromSeconds(30)));
            },
            CancellationToken.None);
        Assert.Equal("cached-catalog-page", cachedHit.Value);
        Assert.Equal(1, factoryCalls);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
