using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace ProductsFlow.Observability.Hardening;

/// <summary>
/// Помощник HTTP-кэширования (RFC 9110): выставляет <c>Cache-Control</c>, <c>Vary</c>, слабый <c>ETag</c>
/// и возвращает <c>304 Not Modified</c> при совпадении <c>If-None-Match</c>.
/// При наличии заголовка <c>Authorization</c> на эндпоинтах с опциональной аутентификацией принудительно
/// выставляет <c>private, no-store</c>, исключая утечку приватных данных через CDN/прокси.
/// </summary>
public static class HttpCacheHeaders
{
    /// <summary>
    /// Вычисляет детерминированный слабый <c>ETag</c> (<c>W/"..."</c>) по канонической строке состояния ресурса.
    /// </summary>
    /// <param name="canonicalContent">Каноническое строковое представление состояния ресурса.</param>
    /// <returns>Значение заголовка <c>ETag</c> в формате RFC 9110.</returns>
    public static string ComputeWeakETag(string canonicalContent)
    {
        ArgumentNullException.ThrowIfNull(canonicalContent);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalContent));
        return $"W/\"{Convert.ToHexString(hash.AsSpan(0, 8))}\"";
    }

    /// <summary>
    /// Вычисляет детерминированный слабый <c>ETag</c> (<c>W/"..."</c>) по JSON-представлению полезной нагрузки.
    /// </summary>
    /// <typeparam name="T">Тип сериализуемого DTO или страницы.</typeparam>
    /// <param name="payload">Полезная нагрузка успешного ответа.</param>
    /// <returns>Значение заголовка <c>ETag</c> в формате RFC 9110.</returns>
    public static string ComputeWeakETag<T>(T payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        var hash = SHA256.HashData(bytes);
        return $"W/\"{Convert.ToHexString(hash.AsSpan(0, 8))}\"";
    }

    /// <summary>
    /// Применяет заголовки публичного кэширования (<c>Cache-Control</c>, <c>Vary</c>, <c>ETag</c>) и проверяет
    /// условный запрос <c>If-None-Match</c>.
    /// </summary>
    /// <param name="httpContext">Контекст текущего HTTP-запроса.</param>
    /// <param name="etag">Вычисленный <c>ETag</c> ресурса.</param>
    /// <param name="maxAgeSeconds">Время свежести в браузере и CDN (секунды).</param>
    /// <param name="staleWhileRevalidateSeconds">Окно <c>stale-while-revalidate</c> для CDN/прокси (секунды).</param>
    /// <param name="varyByAuthorization">
    /// Если <c>true</c> и запрос содержит <c>Authorization</c>, выставляется <c>private, no-store</c> без публичного кэша.
    /// </param>
    /// <returns><c>304 Not Modified</c>, если клиент уже имеет актуальную версию; иначе <c>null</c>.</returns>
    public static IResult? TryApplyPublicCache(
        HttpContext httpContext,
        string etag,
        int maxAgeSeconds,
        int staleWhileRevalidateSeconds,
        bool varyByAuthorization = false)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAgeSeconds, 0);
        ArgumentOutOfRangeException.ThrowIfLessThan(staleWhileRevalidateSeconds, 0);

        if (varyByAuthorization && !string.IsNullOrWhiteSpace(httpContext.Request.Headers.Authorization))
        {
            httpContext.Response.Headers.CacheControl = "private, no-store";
            httpContext.Response.Headers.Vary = "Accept-Encoding, Authorization";
            return null;
        }

        httpContext.Response.Headers.CacheControl =
            $"public, max-age={maxAgeSeconds}, stale-while-revalidate={staleWhileRevalidateSeconds}";
        httpContext.Response.Headers.Vary = varyByAuthorization
            ? "Accept-Encoding, Authorization"
            : "Accept-Encoding";
        httpContext.Response.Headers.ETag = etag;

        return MatchesIfNoneMatch(httpContext.Request, etag)
            ? Results.StatusCode(StatusCodes.Status304NotModified)
            : null;
    }

    /// <summary>
    /// Выполняет слабое сравнение <c>If-None-Match</c> согласно RFC 9110 §13.1.2 (поддерживает список тегов и <c>*</c>).
    /// </summary>
    /// <param name="request">Входящий HTTP-запрос.</param>
    /// <param name="etag">Текущий <c>ETag</c> ресурса.</param>
    /// <returns><c>true</c>, если клиентский тег совпадает с текущим.</returns>
    public static bool MatchesIfNoneMatch(HttpRequest request, string etag)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(etag))
        {
            return false;
        }

        var normalizedTarget = NormalizeWeakTag(etag);
        foreach (var headerValue in request.Headers.IfNoneMatch)
        {
            if (string.IsNullOrWhiteSpace(headerValue))
            {
                continue;
            }

            foreach (var rawCandidate in headerValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (rawCandidate == "*" || string.Equals(NormalizeWeakTag(rawCandidate), normalizedTarget, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string NormalizeWeakTag(string tag)
    {
        var trimmed = tag.Trim();
        return trimmed.StartsWith("W/", StringComparison.OrdinalIgnoreCase)
            ? trimmed[2..].Trim()
            : trimmed;
    }
}
