namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Текущий статус Web-сессии (<c>GET /api/web/v1/auth/session</c>).
/// </summary>
/// <param name="Authenticated">Признак активной аутентифицированной Web-сессии.</param>
/// <param name="CsrfToken">Односессионный CSRF-токен для мутаций либо <c>null</c> для гостя.</param>
public sealed record WebSessionDto(bool Authenticated, string? CsrfToken);
