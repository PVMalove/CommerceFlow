using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application.Errors;

namespace ProductsFlow.Storefront.Host.Api.Auth;

/// <summary>
/// Проверяет заголовок <c>Origin</c> (по строгому белому списку) и <c>X-CSRF-Token</c>
/// (сравнением за константное время) на всех мутирующих маршрутах Web-канала и <c>POST /auth/logout</c>.
/// </summary>
public sealed class BffOriginCsrfValidator(IOptionsMonitor<BffApiOptions> optionsMonitor)
{
    /// <summary>Имя заголовка CSRF-токена Web-канала.</summary>
    public const string CsrfHeaderName = "X-CSRF-Token";

    /// <summary>
    /// Проверяет соответствие <c>Origin</c> и <c>X-CSRF-Token</c> активной Web-сессии.
    /// </summary>
    /// <returns><c>null</c> при успехе либо ошибку <c>403 csrf_failed</c>.</returns>
    public BffError? Validate(HttpRequest request, string expectedCsrfToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var originHeader = request.Headers.Origin.ToString().Trim();
        if (string.IsNullOrEmpty(originHeader))
        {
            return BffErrors.CsrfFailed();
        }

        var allowed = optionsMonitor.CurrentValue.AllowedWebOrigins;
        var originMatched = allowed is { Length: > 0 }
                            && allowed.Any(candidate =>
                                string.Equals(candidate?.Trim().TrimEnd('/'), originHeader.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
        if (!originMatched)
        {
            return BffErrors.CsrfFailed();
        }

        var csrfHeader = request.Headers[CsrfHeaderName].ToString();
        if (string.IsNullOrEmpty(csrfHeader) || string.IsNullOrEmpty(expectedCsrfToken))
        {
            return BffErrors.CsrfFailed();
        }

        var left = Encoding.UTF8.GetBytes(csrfHeader);
        var right = Encoding.UTF8.GetBytes(expectedCsrfToken);
        if (left.Length != right.Length || !CryptographicOperations.FixedTimeEquals(left, right))
        {
            return BffErrors.CsrfFailed();
        }

        return null;
    }
}
