using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ProductsFlow.Security.Identity.Abstractions;
using ProductsFlow.Support.Application.Identity;
using ProductsFlow.Support.Application.Tickets;

namespace ProductsFlow.Support.IdentityClient;

/// <summary>
/// Порт обмена пользовательского JWT на токен профиля Identity (RFC 8693 Token Exchange).
/// </summary>
public interface ISupportIdentityTokenExchange
{
    /// <summary>
    /// Обменивает входящий Bearer-токен <c>support-api</c> на токен с аудиторией <c>identity-profile</c>.
    /// </summary>
    /// <param name="subjectToken">Входящий JWT пользователя.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Обменянный токен либо <c>null</c> при отказе IdP.</returns>
    Task<string?> ExchangeAsync(string subjectToken, CancellationToken cancellationToken = default);
}

/// <summary>
/// HTTP-шлюз <see cref="ISupportIdentity"/>, проверяющий JWT локально через <see cref="IAccessTokenVerifier"/>,
/// выполняющий опциональный Token Exchange и запрашивающий профиль <c>GET /api/v1/users/me</c>.
/// </summary>
/// <param name="client">Типизированный HTTP-клиент сервиса Identity.</param>
/// <param name="verifier">Локальный верификатор подписи и claim токена.</param>
/// <param name="logger">Структурированный журнал.</param>
/// <param name="exchange">Опциональный клиент Keycloak Token Exchange.</param>
public sealed class SupportIdentityHttpGateway(
    HttpClient client,
    IAccessTokenVerifier verifier,
    ILogger<SupportIdentityHttpGateway> logger,
    ISupportIdentityTokenExchange? exchange = null) : ISupportIdentity
{
    /// <inheritdoc />
    public async Task<SupportActor?> ResolveAsync(string? token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 8192 ||
            token.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            return null;
        }

        var verified = await verifier.VerifyAsync(token, cancellationToken);
        if (verified.IsFailure)
        {
            SupportIdentityLog.TokenVerificationRejected(logger);
            return null;
        }

        var profileToken = token;
        if (exchange is not null)
        {
            profileToken = await exchange.ExchangeAsync(token, cancellationToken);
            if (profileToken is null)
            {
                SupportIdentityLog.TokenExchangeRejected(logger);
                return null;
            }
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", profileToken);
        using var response = await client.SendAsync(request, cancellationToken);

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
            !id.TryGetGuid(out var userId) || userId != verified.Value ||
            !data.TryGetProperty("is_active", out var active) || active.ValueKind != JsonValueKind.True ||
            !data.TryGetProperty("role", out var role) || role.ValueKind != JsonValueKind.String ||
            role.GetString() is not ("admin" or "user"))
        {
            return null;
        }

        return new SupportActor(userId, role.GetString() == "admin");
    }
}

/// <summary>
/// Структурированные журналы клиента Identity Support через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class SupportIdentityLog
{
    [LoggerMessage(EventId = 7331, Level = LogLevel.Debug, Message = "Support Identity JWT verification rejected token")]
    internal static partial void TokenVerificationRejected(ILogger logger);

    [LoggerMessage(EventId = 7332, Level = LogLevel.Warning, Message = "Support Identity Token Exchange did not issue a profile token")]
    internal static partial void TokenExchangeRejected(ILogger logger);
}
