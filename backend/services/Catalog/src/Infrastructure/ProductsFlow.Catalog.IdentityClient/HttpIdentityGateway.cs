using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.IdentityClient;

/// <summary>
/// Запрашивает актуальные полномочия у Identity с опциональным короткоживущим Single-Flight кэшем,
/// без утечек токенов в ошибки/логи и с минимальными аллокациями на горячем пути авторизации.
/// </summary>
/// <param name="client">HTTP-клиент Identity, созданный через <see cref="IHttpClientFactory"/>.</param>
/// <param name="metrics">Опциональные метрики OpenTelemetry/Prometheus для обращений к Identity.</param>
/// <param name="logger">Опциональный логгер неожиданных транспортных и контрактных отказов.</param>
/// <param name="tokenExchange">Обмен токена на аудиторию профиля в режиме Keycloak.</param>
/// <param name="cache">Опциональный Single-Flight кэш активных профилей (ключ SHA-256 от токена).</param>
public sealed class HttpIdentityGateway(
    HttpClient client,
    CatalogIdentityClientMetrics? metrics = null,
    ILogger<HttpIdentityGateway>? logger = null,
    KeycloakIdentityTokenExchange? tokenExchange = null,
    CatalogIdentityResolutionCache? cache = null) : IIdentityGateway
{
    private const string UsersMeEndpoint = "/api/v1/users/me";
    private const string CanonicalUserRole = "user";
    private const string CanonicalAdminRole = "admin";
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 16 };

    /// <summary>
    /// Возвращает пользователя из <c>/api/v1/users/me</c>, передавая bearer-токен только в текущем запросе.
    /// </summary>
    /// <param name="token">Непустой bearer-токен без пробельных и управляющих символов; некорректное значение возвращает отказ в доступе.</param>
    /// <param name="cancellationToken">Токен отмены запроса и чтения ответа.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит пользователя либо именованную ошибку доступа или недоступности Identity.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> отменён вызывающей стороной.</exception>
    /// <remarks>
    /// Принимает исходные snake_case-поля в JSON-объекте или в его поле <c>data</c>.
    /// Таймаут клиента охватывает получение заголовков и тела; повреждённый ответ не даёт полномочий.
    /// </remarks>
    public async Task<Result<IdentityUser, DomainError>> FetchCurrentUserAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startedAt = Stopwatch.GetTimestamp();

        if (!IsValidToken(token))
        {
            RecordMetric("denied", startedAt);
            return Result.Failure<IdentityUser, DomainError>(CatalogApplicationErrors.ProductAccessDenied());
        }

        if (cache is not null)
        {
            return await cache.GetOrFetchAsync(
                token,
                fetchCancellationToken => FetchFromUpstreamAsync(token, startedAt, fetchCancellationToken),
                cancellationToken);
        }

        return await FetchFromUpstreamAsync(token, startedAt, cancellationToken);
    }

    private async Task<Result<IdentityUser, DomainError>> FetchFromUpstreamAsync(
        string token,
        long startedAt,
        CancellationToken cancellationToken)
    {
        try
        {
            if (tokenExchange is not null)
            {
                var exchanged = await tokenExchange.ExchangeAsync(token, cancellationToken);
                if (exchanged.IsFailure)
                {
                    RecordMetric(exchanged.Error.Code == "IDENTITY_UNAVAILABLE" ? "unavailable" : "denied", startedAt);
                    return Result.Failure<IdentityUser, DomainError>(exchanged.Error);
                }

                token = exchanged.Value;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, UsersMeEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            // Буферизация (ResponseContentRead) ограничивает размер тела через HttpClient.MaxResponseContentBufferSize (64 КБ < LOH)
            // и гарантирует действие HttpClient.Timeout до конца чтения тела ответа.
            using var response =
                await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                or HttpStatusCode.NotFound)
            {
                RecordMetric("denied", startedAt);
                return Result.Failure<IdentityUser, DomainError>(CatalogApplicationErrors.ProductAccessDenied());
            }

            if (!response.IsSuccessStatusCode)
            {
                if (logger is not null)
                {
                    CatalogIdentityClientLog.UnexpectedStatus(logger, (int)response.StatusCode);
                }

                RecordMetric("unavailable", startedAt);
                return Result.Failure<IdentityUser, DomainError>(CatalogApplicationErrors.IdentityUnavailable());
            }

            // Читаем напрямую из уже буферизованного потока HttpContent, избегая лишней копии byte[] (ReadAsByteArrayAsync).
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, JsonOptions, cancellationToken);
            var parsed = ReadUser(document.RootElement);
            if (parsed.IsFailure && logger is not null)
            {
                CatalogIdentityClientLog.MalformedPayload(logger);
            }

            RecordMetric(parsed.IsSuccess ? "ok" : "unavailable", startedAt);
            return parsed;
        }
        catch (FormatException)
        {
            RecordMetric("denied", startedAt);
            return Result.Failure<IdentityUser, DomainError>(CatalogApplicationErrors.ProductAccessDenied());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RecordMetric("cancelled", startedAt);
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException
                                              or OperationCanceledException or InvalidOperationException)
        {
            if (logger is not null)
            {
                CatalogIdentityClientLog.TransportFailed(logger, exception.GetType().Name,
                    tokenExchange is null ? exception : null);
            }

            RecordMetric("unavailable", startedAt);
            return Result.Failure<IdentityUser, DomainError>(CatalogApplicationErrors.IdentityUnavailable());
        }
    }

    private void RecordMetric(string outcome, long startedAt)
    {
        if (metrics is null)
        {
            return;
        }

        metrics.Record(outcome, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
    }

    /// <summary>
    /// Проверяет токен без аллокаций через <see cref="ReadOnlySpan{T}"/> вместо LINQ <c>token.Any(...)</c>.
    /// </summary>
    internal static bool IsValidToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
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

    private static Result<IdentityUser, DomainError> ReadUser(JsonElement body)
    {
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("data"u8, out var data))
        {
            body = data;
        }

        if (body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("id"u8, out var id) || id.ValueKind != JsonValueKind.String
            || !id.TryGetGuid(out var userId) || userId == Guid.Empty
            || !body.TryGetProperty("role"u8, out var role) || role.ValueKind != JsonValueKind.String
            || !TryReadRole(role, out var canonicalRole)
            || !body.TryGetProperty("is_active"u8, out var active)
            || active.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return Result.Failure<IdentityUser, DomainError>(CatalogApplicationErrors.IdentityUnavailable());
        }

        return Result.Success<IdentityUser, DomainError>(
            new IdentityUser(userId, canonicalRole, active.GetBoolean()));
    }

    /// <summary>
    /// Сверяет роль по UTF-8 байтам без аллокации промежуточной <see cref="string"/>
    /// и возвращает каноническое имя для <see cref="IdentityRole"/>.
    /// </summary>
    private static bool TryReadRole(JsonElement roleElement, out string canonicalRole)
    {
        if (roleElement.ValueEquals("user"u8))
        {
            canonicalRole = ToCanonicalRole(IdentityRole.User);
            return true;
        }

        if (roleElement.ValueEquals("admin"u8))
        {
            canonicalRole = ToCanonicalRole(IdentityRole.Admin);
            return true;
        }

        canonicalRole = string.Empty;
        return false;
    }

    private static string ToCanonicalRole(IdentityRole role) => role switch
    {
        IdentityRole.Admin => CanonicalAdminRole,
        _ => CanonicalUserRole
    };
}
