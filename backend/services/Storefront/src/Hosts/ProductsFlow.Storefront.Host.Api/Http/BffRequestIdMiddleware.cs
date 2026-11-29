using System.Text.RegularExpressions;

namespace ProductsFlow.Storefront.Host.Api.Http;

/// <summary>
/// Гарантирует присутствие безопасного заголовка <c>X-Request-Id</c> на каждом ответе BFF
/// (включая редиректы, 204 и ошибки).
/// </summary>
public sealed partial class BffRequestIdMiddleware(RequestDelegate next)
{
    /// <summary>Имя заголовка идентификатора запроса.</summary>
    public const string HeaderName = "X-Request-Id";

    [GeneratedRegex("^[A-Za-z0-9._-]{8,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeRequestIdPattern();

    /// <summary>
    /// Принимает безопасный входящий <c>X-Request-Id</c> либо генерирует новый UUID и добавляет его в ответ.
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var incoming = context.Request.Headers[HeaderName].ToString().Trim();
        var requestId = SafeRequestIdPattern().IsMatch(incoming)
            ? incoming
            : Guid.NewGuid().ToString("N");

        context.TraceIdentifier = requestId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = requestId;
            return Task.CompletedTask;
        });

        await next(context);
    }
}
