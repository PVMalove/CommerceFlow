using ProductsFlow.Support.Api.Authentication;
using ProductsFlow.Support.Application.Tickets;

namespace ProductsFlow.Support.Host.Api.Authentication;

/// <summary>
/// Zero-Alloc обёртка авторизованного участника <see cref="SupportActor"/>,
/// извлекаемого напрямую из <see cref="HttpContext.Items"/> после проверки <c>SupportAccessFilter</c>
/// без использования <c>IHttpContextAccessor</c>.
/// </summary>
/// <param name="Value">Подтверждённый участник операции.</param>
public readonly record struct AuthenticatedSupportActor(SupportActor Value)
{
    /// <summary>
    /// Извлекает авторизованного участника из текущего <see cref="HttpContext"/> после выполнения <c>SupportAccessFilter</c>.
    /// </summary>
    /// <param name="context">Текущий HTTP-контекст.</param>
    /// <returns>Подтверждённый участник.</returns>
    public static AuthenticatedSupportActor From(HttpContext context) =>
        new(SupportAccessFilter.Current(context));
}
