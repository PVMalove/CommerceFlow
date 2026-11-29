using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.IdentityClient;

/// <summary>
/// Короткоживущий Single-Flight кэш полномочий Identity для Catalog (ключ — SHA-256 от bearer-токена,
/// сырой JWT в памяти не хранится; кэшируются только активные успешные профили, отказы не кэшируются).
/// </summary>
public sealed class CatalogIdentityResolutionCache
{
    private readonly ConcurrentDictionary<string, CacheEntry> entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<Result<IdentityUser, DomainError>>>> inFlight = new(StringComparer.Ordinal);
    private readonly IOptionsMonitor<CatalogIdentityClientOptions>? optionsMonitor;
    private readonly TimeProvider clock;
    private readonly TimeSpan? fixedTtl;
    private readonly int? fixedMaxEntries;

    /// <summary>
    /// Создаёт кэш с динамическими параметрами из <see cref="IOptionsMonitor{TOptions}"/>.
    /// </summary>
    /// <param name="optionsMonitor">Монитор параметров <see cref="CatalogIdentityClientOptions"/>.</param>
    /// <param name="clock">Источник времени UTC.</param>
    public CatalogIdentityResolutionCache(
        IOptionsMonitor<CatalogIdentityClientOptions> optionsMonitor,
        TimeProvider? clock = null)
    {
        this.optionsMonitor = optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor));
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Создаёт кэш с фиксированным TTL и лимитом записей (для тестов и автономной конфигурации).
    /// </summary>
    /// <param name="ttl">Время жизни записи в кэше (<see cref="TimeSpan.Zero"/> отключает кэширование).</param>
    /// <param name="maxEntries">Максимальное число записей в кэше.</param>
    /// <param name="clock">Источник времени UTC.</param>
    public CatalogIdentityResolutionCache(
        TimeSpan ttl,
        int maxEntries = 4096,
        TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);

        this.fixedTtl = ttl;
        this.fixedMaxEntries = maxEntries;
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Возвращает закэшированный профиль пользователя или однократно загружает его через <paramref name="factory"/>
    /// с защитой от Cache Stampede (Single-Flight).
    /// </summary>
    /// <param name="token">Валидный bearer-токен.</param>
    /// <param name="factory">Асинхронная фабрика обращения к Identity.</param>
    /// <param name="cancellationToken">Токен отмены ожидания.</param>
    /// <returns>Результат разрешения полномочий пользователя.</returns>
    public async Task<Result<IdentityUser, DomainError>> GetOrFetchAsync(
        string token,
        Func<CancellationToken, Task<Result<IdentityUser, DomainError>>> factory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);
        ArgumentNullException.ThrowIfNull(factory);

        var ttl = ResolveTtl();
        if (ttl <= TimeSpan.Zero)
        {
            return await factory(cancellationToken);
        }

        var key = ComputeKey(token);
        var now = this.clock.GetUtcNow();
        if (this.entries.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
        {
            return Result.Success<IdentityUser, DomainError>(cached.User);
        }

        var lazy = this.inFlight.GetOrAdd(
            key,
            _ => new Lazy<Task<Result<IdentityUser, DomainError>>>(
                () => FetchAndPopulateAsync(key, ttl, factory),
                LazyThreadSafetyMode.ExecutionAndPublication));

        return await lazy.Value.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Удаляет все закэшированные токены указанного пользователя (например, при событии блокировки/удаления).
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    public void InvalidateUser(Guid userId)
    {
        foreach (var pair in this.entries)
        {
            if (pair.Value.User.Id == userId)
            {
                this.entries.TryRemove(pair.Key, out _);
            }
        }
    }

    private async Task<Result<IdentityUser, DomainError>> FetchAndPopulateAsync(
        string key,
        TimeSpan ttl,
        Func<CancellationToken, Task<Result<IdentityUser, DomainError>>> factory)
    {
        try
        {
            var result = await factory(CancellationToken.None);
            if (result.IsSuccess && result.Value.IsActive)
            {
                var now = this.clock.GetUtcNow();
                var maxEntries = ResolveMaxEntries();
                if (this.entries.Count >= maxEntries)
                {
                    EvictExpired(now);
                }

                if (this.entries.Count < maxEntries)
                {
                    this.entries[key] = new CacheEntry(result.Value, now + ttl);
                }
            }

            return result;
        }
        finally
        {
            this.inFlight.TryRemove(key, out _);
        }
    }

    private TimeSpan ResolveTtl() =>
        this.fixedTtl ?? TimeSpan.FromSeconds(Math.Max(0, this.optionsMonitor!.CurrentValue.CacheTtlSeconds));

    private int ResolveMaxEntries() =>
        this.fixedMaxEntries ?? Math.Max(64, this.optionsMonitor!.CurrentValue.CacheMaxEntries);

    private void EvictExpired(DateTimeOffset now)
    {
        foreach (var pair in this.entries)
        {
            if (pair.Value.ExpiresAt <= now)
            {
                this.entries.TryRemove(pair.Key, out _);
            }
        }
    }

    private static string ComputeKey(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private sealed record CacheEntry(IdentityUser User, DateTimeOffset ExpiresAt);
}
