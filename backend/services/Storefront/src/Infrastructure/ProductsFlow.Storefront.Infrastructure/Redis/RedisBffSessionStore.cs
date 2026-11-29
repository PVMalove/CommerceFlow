using System.Text.Json;
using Microsoft.Extensions.Logging;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Application.Errors;
using StackExchange.Redis;

namespace ProductsFlow.Storefront.Infrastructure.Redis;

/// <summary>
/// Хранилище Web-сессий и одноразовых OIDC-состояний в Redis с шифрованием <see cref="BffSessionCipher"/> (<c>AES-256-GCM</c>).
/// При отказе Redis возвращает <c>503 upstream_unavailable</c> только для Web-маршрутов.
/// </summary>
public sealed class RedisBffSessionStore(
    IConnectionMultiplexer redis,
    BffSessionCipher cipher,
    ILogger<RedisBffSessionStore> logger)
    : IBffSessionStore
{
    private const string SessionKeyPrefix = "bff:web:session:v1:";
    private const string OidcStateKeyPrefix = "bff:web:oidc-state:v1:";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public async Task<BffOutcome<bool>> SaveOidcStateAsync(
        BffOidcStateRecord stateRecord,
        TimeSpan ttl,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stateRecord);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var payload = cipher.Encrypt(JsonSerializer.Serialize(stateRecord, JsonOptions));
            var saved = await redis.GetDatabase().StringSetAsync(
                OidcStateKeyPrefix + stateRecord.State,
                payload,
                ttl,
                When.NotExists);
            return BffOutcome<bool>.Success(saved);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "Redis unavailable while saving Web OIDC state.");
            return BffOutcome<bool>.Failure(BffErrors.UpstreamUnavailable("Хранилище Web-сессий временно недоступно."));
        }
    }

    /// <inheritdoc />
    public async Task<BffOutcome<BffOidcStateRecord?>> ConsumeOidcStateAsync(
        string state,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(state))
        {
            return BffOutcome<BffOidcStateRecord?>.Success(null);
        }

        try
        {
            var value = await redis.GetDatabase().StringGetDeleteAsync(OidcStateKeyPrefix + state);
            if (!value.HasValue)
            {
                return BffOutcome<BffOidcStateRecord?>.Success(null);
            }

            if (!cipher.TryDecrypt(value.ToString(), out var json) || string.IsNullOrEmpty(json))
            {
                return BffOutcome<BffOidcStateRecord?>.Success(null);
            }

            var record = JsonSerializer.Deserialize<BffOidcStateRecord>(json, JsonOptions);
            return BffOutcome<BffOidcStateRecord?>.Success(record);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "Redis unavailable while consuming Web OIDC state.");
            return BffOutcome<BffOidcStateRecord?>.Failure(BffErrors.UpstreamUnavailable("Хранилище Web-сессий временно недоступно."));
        }
    }

    /// <inheritdoc />
    public async Task<BffOutcome<bool>> SaveSessionAsync(
        BffSessionData session,
        TimeSpan ttl,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var payload = cipher.Encrypt(JsonSerializer.Serialize(session, JsonOptions));
            var saved = await redis.GetDatabase().StringSetAsync(
                SessionKeyPrefix + session.SessionId,
                payload,
                ttl);
            return BffOutcome<bool>.Success(saved);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "Redis unavailable while saving Web session.");
            return BffOutcome<bool>.Failure(BffErrors.UpstreamUnavailable("Хранилище Web-сессий временно недоступно."));
        }
    }

    /// <inheritdoc />
    public async Task<BffOutcome<BffSessionData?>> GetSessionAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return BffOutcome<BffSessionData?>.Success(null);
        }

        try
        {
            var value = await redis.GetDatabase().StringGetAsync(SessionKeyPrefix + sessionId);
            if (!value.HasValue)
            {
                return BffOutcome<BffSessionData?>.Success(null);
            }

            if (!cipher.TryDecrypt(value.ToString(), out var json) || string.IsNullOrEmpty(json))
            {
                return BffOutcome<BffSessionData?>.Success(null);
            }

            var session = JsonSerializer.Deserialize<BffSessionData>(json, JsonOptions);
            return BffOutcome<BffSessionData?>.Success(session);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "Redis unavailable while reading Web session.");
            return BffOutcome<BffSessionData?>.Failure(BffErrors.UpstreamUnavailable("Хранилище Web-сессий временно недоступно."));
        }
    }

    /// <inheritdoc />
    public async Task<BffOutcome<bool>> DeleteSessionAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return BffOutcome<bool>.Success(true);
        }

        try
        {
            var deleted = await redis.GetDatabase().KeyDeleteAsync(SessionKeyPrefix + sessionId);
            return BffOutcome<bool>.Success(deleted);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "Redis unavailable while deleting Web session.");
            return BffOutcome<bool>.Failure(BffErrors.UpstreamUnavailable("Хранилище Web-сессий временно недоступно."));
        }
    }

    /// <inheritdoc />
    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!redis.IsConnected)
            {
                return false;
            }

            await redis.GetDatabase().PingAsync();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
