using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProductsFlow.Security.Identity.Abstractions;
using ProductsFlow.Support.Application.Identity;
using ProductsFlow.Support.Application.Tickets;

namespace ProductsFlow.Support.Infrastructure.Identity;

/// <summary>
/// Короткоживущий кэш профилей операторов/пользователей с защитой от Cache Stampede (Single-Flight).
/// Ключом выступает SHA-256 хэш токена (сырой токен в памяти не хранится); отказы не кэшируются.
/// </summary>
internal sealed class SupportIdentityResolutionCache
{
    private const int MaxEntries = 4096;
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(15);

    private readonly ConcurrentDictionary<string, CacheEntry> entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<SupportActor?>>> inFlight = new(StringComparer.Ordinal);
    private readonly TimeProvider clock;
    private readonly TimeSpan ttl;

    public SupportIdentityResolutionCache(TimeProvider? clock = null, TimeSpan? ttl = null)
    {
        this.clock = clock ?? TimeProvider.System;
        this.ttl = ttl ?? DefaultTtl;
    }

    public async Task<SupportActor?> GetOrFetchAsync(
        string token,
        Func<CancellationToken, Task<SupportActor?>> factory,
        CancellationToken cancellationToken)
    {
        var key = ComputeKey(token);
        var now = this.clock.GetUtcNow();
        if (this.entries.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
        {
            return cached.Actor;
        }

        var lazy = this.inFlight.GetOrAdd(
            key,
            _ => new Lazy<Task<SupportActor?>>(
                () => FetchAndPopulateAsync(key, factory),
                LazyThreadSafetyMode.ExecutionAndPublication));

        return await lazy.Value.WaitAsync(cancellationToken);
    }

    private async Task<SupportActor?> FetchAndPopulateAsync(
        string key,
        Func<CancellationToken, Task<SupportActor?>> factory)
    {
        try
        {
            var actor = await factory(CancellationToken.None);
            if (actor is not null)
            {
                var now = this.clock.GetUtcNow();
                if (this.entries.Count >= MaxEntries)
                {
                    EvictExpired(now);
                }

                if (this.entries.Count < MaxEntries)
                {
                    this.entries[key] = new CacheEntry(actor, now + this.ttl);
                }
            }

            return actor;
        }
        finally
        {
            this.inFlight.TryRemove(key, out _);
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

    private static string ComputeKey(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private sealed record CacheEntry(SupportActor Actor, DateTimeOffset ExpiresAt);
}

internal sealed class SupportIdentityGateway : ISupportIdentity
{
    private readonly HttpClient client;
    private readonly IAccessTokenVerifier verifier;
    private readonly SupportKeycloakTokenExchange? exchange;
    private readonly SupportIdentityResolutionCache? cache;

    public SupportIdentityGateway(
        HttpClient client,
        IAccessTokenVerifier verifier,
        SupportKeycloakTokenExchange? exchange = null,
        SupportIdentityResolutionCache? cache = null)
    {
        this.client = client;
        this.verifier = verifier;
        this.exchange = exchange;
        this.cache = cache;
    }

    public async Task<SupportActor?> ResolveAsync(string? token, CancellationToken cancellationToken)
    {
        if (!IsValidToken(token))
        {
            return null;
        }

        // Всегда сначала проверяем JWT локально (подпись, срок действия, аудитория),
        // чтобы просроченный токен отклонялся немедленно, даже при наличии кэша.
        var verified = await this.verifier.VerifyAsync(token!, cancellationToken);
        if (verified.IsFailure)
        {
            return null;
        }

        if (this.cache is not null)
        {
            return await this.cache.GetOrFetchAsync(
                token!,
                ct => FetchProfileAsync(token!, verified.Value, ct),
                cancellationToken);
        }

        return await FetchProfileAsync(token!, verified.Value, cancellationToken);
    }

    private async Task<SupportActor?> FetchProfileAsync(
        string token,
        Guid expectedUserId,
        CancellationToken cancellationToken)
    {
        var profileToken = token;
        if (this.exchange is not null)
        {
            profileToken = await this.exchange.ExchangeAsync(token, cancellationToken);
            if (profileToken is null)
            {
                return null;
            }
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", profileToken);
        using var response = await this.client.SendAsync(request, cancellationToken);

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        var data = document.RootElement;
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("data", out var envelope))
        {
            data = envelope;
        }

        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
            !id.TryGetGuid(out var userId) || userId != expectedUserId ||
            !data.TryGetProperty("is_active", out var active) || active.ValueKind != JsonValueKind.True ||
            !data.TryGetProperty("role", out var role) || role.ValueKind != JsonValueKind.String ||
            role.GetString() is not ("admin" or "user"))
        {
            return null;
        }

        return new SupportActor(userId, role.GetString() == "admin");
    }

    private static bool IsValidToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 8192)
        {
            return false;
        }

        var span = token.AsSpan();
        for (var index = 0; index < span.Length; index++)
        {
            var character = span[index];
            if (char.IsWhiteSpace(character) || char.IsControl(character))
            {
                return false;
            }
        }

        return true;
    }
}
