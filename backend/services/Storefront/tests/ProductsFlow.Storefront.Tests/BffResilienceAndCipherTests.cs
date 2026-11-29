using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Application.Services;
using ProductsFlow.Storefront.Infrastructure;
using ProductsFlow.Storefront.Infrastructure.Redis;
using ProductsFlow.Storefront.Infrastructure.Resilience;
using Xunit;

namespace ProductsFlow.Storefront.Tests;

/// <summary>
/// Модульные тесты шифрования Web-сессий (<see cref="BffSessionCipher"/>), 5% бюджета повторов (<see cref="BffRetryBudget"/>)
/// и правил безопасности подписанных URL при кэшировании витрины (<see cref="BffCustomerFacade"/>).
/// </summary>
public sealed class BffResilienceAndCipherTests
{
    /// <summary>Проверяет AES-256-GCM шифрование, защиту от подмены и ротацию ключей v1 → v2.</summary>
    [Fact]
    public void SessionCipherSupportsEncryptionTamperDetectionAndKeyRotation()
    {
        var v1Options = new StaticOptionsMonitor<BffRedisOptions>(new BffRedisOptions
        {
            SessionEncryptionKeyVersion = "v1",
            SessionEncryptionKey = "key-v1-secret-material"
        });
        var cipherV1 = new BffSessionCipher(v1Options);
        var encrypted = cipherV1.Encrypt("{\"user\":\"alice\"}");

        Assert.StartsWith("v1:", encrypted, StringComparison.Ordinal);
        Assert.True(cipherV1.TryDecrypt(encrypted, out var plainV1));
        Assert.Equal("{\"user\":\"alice\"}", plainV1);

        // Подмена байта должна отвергаться тегом аутентификации GCM.
        var tampered = encrypted[..^2] + (encrypted[^1] == 'A' ? "BB" : "AA");
        Assert.False(cipherV1.TryDecrypt(tampered, out _));

        // Ротация на v2 с сохранением v1 в PreviousSessionEncryptionKeys расшифровывает старые сессии.
        var v2Options = new StaticOptionsMonitor<BffRedisOptions>(new BffRedisOptions
        {
            SessionEncryptionKeyVersion = "v2",
            SessionEncryptionKey = "key-v2-new-secret-material",
            PreviousSessionEncryptionKeys = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["v1"] = "key-v1-secret-material"
            }
        });
        var cipherV2 = new BffSessionCipher(v2Options);
        Assert.True(cipherV2.TryDecrypt(encrypted, out var rotatedPlain));
        Assert.Equal("{\"user\":\"alice\"}", rotatedPlain);
    }

    /// <summary>Проверяет ограничение 5% бюджета повторов для идемпотентных чтений.</summary>
    [Fact]
    public void RetryBudgetEnforcesFivePercentCap()
    {
        var budget = new BffRetryBudget(maxRetryRatio: 0.05, minRequests: 20);
        for (var i = 0; i < 40; i++)
        {
            budget.RecordRequest();
        }

        // 5% от 40 запросов = максимум 2 повтора.
        Assert.True(budget.TryConsumeRetry());
        Assert.True(budget.TryConsumeRetry());
        Assert.False(budget.TryConsumeRetry());
    }

    /// <summary>Проверяет запрет кэширования ответов с подписанными URL неизвестного или малого срока жизни.</summary>
    [Fact]
    public void PublicCacheSkipsSignedUrlsWithUnknownOrShortLifetime()
    {
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var options = new BffApplicationOptions
        {
            CatalogCacheTtlSeconds = 30,
            CacheJitterPercent = 0,
            SignedImageUrlSafetyMarginSeconds = 60
        };
        var facade = new BffCustomerFacade(
            catalogClient: null!,
            orderClient: null!,
            identityClient: null!,
            tokenExchangeClient: null!,
            publicCache: null!,
            new StaticOptionsMonitor<BffApplicationOptions>(options),
            clock,
            NullLogger<BffCustomerFacade>.Instance);

        // Обычный публичный URL кэшируется.
        var publicTtl = facade.ComputeSafeCacheTtl(
            TimeSpan.FromSeconds(30),
            ["https://cdn.example/products/1.jpg"],
            options);
        Assert.Equal(TimeSpan.FromSeconds(30), publicTtl);

        // Подписанный URL без срока жизни НЕ кэшируется.
        var unknownSignedTtl = facade.ComputeSafeCacheTtl(
            TimeSpan.FromSeconds(30),
            ["https://media.example/p.jpg?X-Amz-Signature=abc123"],
            options);
        Assert.Null(unknownSignedTtl);

        // Подписанный URL с малым запасом (45 сек < 60 сек safety margin) НЕ кэшируется.
        var shortSignedTtl = facade.ComputeSafeCacheTtl(
            TimeSpan.FromSeconds(30),
            ["https://media.example/p.jpg?X-Amz-Signature=abc&X-Amz-Date=20261129T100000Z&X-Amz-Expires=45"],
            options);
        Assert.Null(shortSignedTtl);

        // Подписанный URL с запасом 300 сек кэшируется на 30 сек.
        var longSignedTtl = facade.ComputeSafeCacheTtl(
            TimeSpan.FromSeconds(30),
            ["https://media.example/p.jpg?X-Amz-Signature=abc&X-Amz-Date=20261129T100000Z&X-Amz-Expires=300"],
            options);
        Assert.Equal(TimeSpan.FromSeconds(30), longSignedTtl);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
