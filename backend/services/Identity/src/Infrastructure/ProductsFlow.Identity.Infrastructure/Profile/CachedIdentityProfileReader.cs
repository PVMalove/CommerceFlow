using System.Collections.Concurrent;
using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Infrastructure.Profile;

/// <summary>
/// Декоратор <see cref="IIdentityProfileReader"/> с коротким TTL (30 с), защитой от Cache Stampede (Single-Flight),
/// мгновенной локальной инвалидацией и опциональной межподовой рассылкой через <see cref="IIdentityProfileInvalidationPublisher"/>.
/// </summary>
/// <param name="inner">Основной источник профилей (PostgreSQL).</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="ttl">Время жизни записи в кэше (по умолчанию 30 секунд).</param>
/// <param name="invalidationPublisher">Опциональный издатель межподовой инвалидации.</param>
public sealed class CachedIdentityProfileReader(
    IIdentityProfileReader inner,
    TimeProvider? clock = null,
    TimeSpan? ttl = null,
    IIdentityProfileInvalidationPublisher? invalidationPublisher = null) : IIdentityProfileReader, IIdentityProfileCacheInvalidator
{
    private const int MaxEntries = 10_000;
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(30);

    private readonly IIdentityProfileReader inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly TimeSpan ttl = ttl ?? DefaultTtl;
    private readonly IIdentityProfileInvalidationPublisher? invalidationPublisher = invalidationPublisher;
    private readonly ConcurrentDictionary<Guid, CacheEntry> entries = new();
    private readonly ConcurrentDictionary<Guid, Lazy<Task<Result<UserProfileView, DomainError>>>> inFlight = new();

    /// <inheritdoc />
    public async Task<Result<UserProfileView, DomainError>> GetProfileAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var now = this.clock.GetUtcNow();
        if (this.entries.TryGetValue(userId, out var cached) && cached.ExpiresAt > now)
        {
            return Result.Success<UserProfileView, DomainError>(cached.Profile);
        }

        var lazy = this.inFlight.GetOrAdd(
            userId,
            id => new Lazy<Task<Result<UserProfileView, DomainError>>>(
                () => FetchAndCacheAsync(id),
                LazyThreadSafetyMode.ExecutionAndPublication));

        return await lazy.Value.WaitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public void Invalidate(Guid userId)
    {
        InvalidateLocal(userId);
        this.invalidationPublisher?.PublishInvalidation(userId);
    }

    /// <summary>
    /// Удаляет запись пользователя только из локального кэша текущего пода (используется при получении
    /// межподового уведомления <c>NOTIFY</c>, чтобы избежать повторной широковещательной рассылки).
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    public void InvalidateLocal(Guid userId)
    {
        this.entries.TryRemove(userId, out _);
    }

    private async Task<Result<UserProfileView, DomainError>> FetchAndCacheAsync(Guid userId)
    {
        try
        {
            var result = await this.inner.GetProfileAsync(userId, CancellationToken.None);
            if (result.IsSuccess)
            {
                var now = this.clock.GetUtcNow();
                if (this.entries.Count >= MaxEntries)
                {
                    EvictExpired(now);
                }

                if (this.entries.Count < MaxEntries)
                {
                    this.entries[userId] = new CacheEntry(result.Value, now + this.ttl);
                }
            }

            return result;
        }
        finally
        {
            this.inFlight.TryRemove(userId, out _);
        }
    }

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

    private sealed record CacheEntry(UserProfileView Profile, DateTimeOffset ExpiresAt);
}
