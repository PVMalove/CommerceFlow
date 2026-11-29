using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Http;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.IdentityClient;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Observability.Hardening;

namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Тесты Highload P3 для Catalog: Single-Flight кэширование полномочий Identity
/// (<see cref="CatalogIdentityResolutionCache"/>) и HTTP-кэширование (<c>Cache-Control</c>, <c>ETag</c>, <c>304</c>).
/// </summary>
public sealed class CatalogHighloadP3Tests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 11, 29, 7, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Проверяет <see cref="CatalogIdentityResolutionCache"/>: Single-Flight слияние конкурентных запросов,
    /// кэширование только активных пользователей, сброс по <see cref="CatalogIdentityResolutionCache.InvalidateUser"/>
    /// и отказ от кэширования ошибок и неактивных профилей.
    /// </summary>
    [Fact]
    public async Task IdentityResolutionCacheCoalescesConcurrentRequestsAndSkipsFailuresAndInactiveUsers()
    {
        var clock = new AdjustableClock(BaseUtc);
        var cache = new CatalogIdentityResolutionCache(TimeSpan.FromSeconds(15), maxEntries: 128, clock: clock);
        var activeUser = new IdentityUser(Guid.NewGuid(), "admin", IsActive: true);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var upstreamCalls = 0;

        Task<Result<IdentityUser, DomainError>> SlowFetch(CancellationToken cancellationToken) =>
            Task.Run(async () =>
            {
                Interlocked.Increment(ref upstreamCalls);
                await gate.Task.WaitAsync(cancellationToken);
                return Result.Success<IdentityUser, DomainError>(activeUser);
            }, cancellationToken);

        var t1 = cache.GetOrFetchAsync("jwt-active", SlowFetch);
        var t2 = cache.GetOrFetchAsync("jwt-active", SlowFetch);
        var t3 = cache.GetOrFetchAsync("jwt-active", SlowFetch);
        gate.SetResult();

        var results = await Task.WhenAll(t1, t2, t3);
        Assert.All(results, item => Assert.True(item.IsSuccess));
        Assert.Equal(1, upstreamCalls);

        // Повторный вызов в пределах TTL обслуживается из кэша.
        var cached = await cache.GetOrFetchAsync("jwt-active", _ =>
        {
            Interlocked.Increment(ref upstreamCalls);
            return Task.FromResult(Result.Success<IdentityUser, DomainError>(activeUser));
        });
        Assert.True(cached.IsSuccess);
        Assert.Equal(1, upstreamCalls);

        // Явная инвалидация сбрасывает кэш пользователя.
        cache.InvalidateUser(activeUser.Id);
        var afterInvalidate = await cache.GetOrFetchAsync("jwt-active", _ =>
        {
            Interlocked.Increment(ref upstreamCalls);
            return Task.FromResult(Result.Success<IdentityUser, DomainError>(activeUser));
        });
        Assert.True(afterInvalidate.IsSuccess);
        Assert.Equal(2, upstreamCalls);

        // Истечение TTL вызывает обновление.
        clock.Advance(TimeSpan.FromSeconds(16));
        _ = await cache.GetOrFetchAsync("jwt-active", _ =>
        {
            Interlocked.Increment(ref upstreamCalls);
            return Task.FromResult(Result.Success<IdentityUser, DomainError>(activeUser));
        });
        Assert.Equal(3, upstreamCalls);

        // Ошибки и неактивные профили не кэшируются.
        var failureCalls = 0;
        for (var i = 0; i < 2; i++)
        {
            var err = await cache.GetOrFetchAsync("jwt-fail", _ =>
            {
                failureCalls++;
                return Task.FromResult(Result.Failure<IdentityUser, DomainError>(CatalogApplicationErrors.IdentityUnavailable()));
            });
            Assert.True(err.IsFailure);
        }

        Assert.Equal(2, failureCalls);

        var inactiveCalls = 0;
        var inactiveUser = new IdentityUser(Guid.NewGuid(), "user", IsActive: false);
        for (var i = 0; i < 2; i++)
        {
            var inactive = await cache.GetOrFetchAsync("jwt-inactive", _ =>
            {
                inactiveCalls++;
                return Task.FromResult(Result.Success<IdentityUser, DomainError>(inactiveUser));
            });
            Assert.True(inactive.IsSuccess);
            Assert.False(inactive.Value.IsActive);
        }

        Assert.Equal(2, inactiveCalls);
    }

    /// <summary>
    /// Проверяет <see cref="HttpCacheHeaders"/>: анонимные ответы получают <c>public</c> + <c>ETag</c>
    /// и возвращают <c>304 Not Modified</c> при совпадении <c>If-None-Match</c>,
    /// а запросы с <c>Authorization</c> принудительно получают <c>private, no-store</c>.
    /// </summary>
    [Fact]
    public void HttpCacheHeadersAppliesPublicCacheAnd304AndProtectsAuthorizedResponses()
    {
        var etag = HttpCacheHeaders.ComputeWeakETag("product:v1");
        Assert.StartsWith("W/\"", etag, StringComparison.Ordinal);

        // 1. Анонимный запрос без If-None-Match -> 200 с public Cache-Control и ETag.
        var anonymousContext = new DefaultHttpContext();
        var miss = HttpCacheHeaders.TryApplyPublicCache(
            anonymousContext,
            etag,
            maxAgeSeconds: 30,
            staleWhileRevalidateSeconds: 60,
            varyByAuthorization: true);
        Assert.Null(miss);
        Assert.Equal("public, max-age=30, stale-while-revalidate=60", anonymousContext.Response.Headers.CacheControl.ToString());
        Assert.Equal(etag, anonymousContext.Response.Headers.ETag.ToString());
        Assert.Equal("Accept-Encoding, Authorization", anonymousContext.Response.Headers.Vary.ToString());

        // 2. Повторный запрос с совпадающим If-None-Match -> 304 Not Modified.
        var conditionalContext = new DefaultHttpContext();
        conditionalContext.Request.Headers.IfNoneMatch = etag;
        var hit = HttpCacheHeaders.TryApplyPublicCache(
            conditionalContext,
            etag,
            maxAgeSeconds: 30,
            staleWhileRevalidateSeconds: 60,
            varyByAuthorization: true);
        Assert.NotNull(hit);
        Assert.IsAssignableFrom<IStatusCodeHttpResult>(hit);
        Assert.Equal(StatusCodes.Status304NotModified, ((IStatusCodeHttpResult)hit).StatusCode);

        // 3. Авторизованный запрос -> строго private, no-store (без ETag и без 304).
        var authContext = new DefaultHttpContext();
        authContext.Request.Headers.Authorization = "Bearer secret-jwt";
        authContext.Request.Headers.IfNoneMatch = etag;
        var authResult = HttpCacheHeaders.TryApplyPublicCache(
            authContext,
            etag,
            maxAgeSeconds: 30,
            staleWhileRevalidateSeconds: 60,
            varyByAuthorization: true);
        Assert.Null(authResult);
        Assert.Equal("private, no-store", authContext.Response.Headers.CacheControl.ToString());
        Assert.True(string.IsNullOrEmpty(authContext.Response.Headers.ETag));
    }

    private sealed class AdjustableClock(DateTimeOffset current) : TimeProvider
    {
        private DateTimeOffset now = current;
        public override DateTimeOffset GetUtcNow() => this.now;
        public void Advance(TimeSpan delta) => this.now = this.now.Add(delta);
    }
}
