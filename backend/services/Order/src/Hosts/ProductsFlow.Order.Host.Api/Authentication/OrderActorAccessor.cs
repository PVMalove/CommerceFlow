using ProductsFlow.Kernel.Platform.Security;

namespace ProductsFlow.Order.Host.Api.Authentication;

/// <summary>
/// Извлекает подтверждённого участника из <see cref="IOrderActorFeature"/> (O(1) fast path без <c>IHttpContextAccessor</c>),
/// с резервным чтением <c>ClaimsPrincipal</c> для модульных HTTP-тестов.
/// </summary>
public sealed class OrderActorAccessor
{
    /// <summary>
    /// Возвращает пару <c>(Actor, BearerToken)</c> либо <c>null</c> для анонимного запроса.
    /// </summary>
    /// <param name="context">Контекст текущего HTTP-запроса.</param>
    /// <returns>Данные аутентифицированного участника либо <c>null</c>.</returns>
    public (Actor Actor, string BearerToken)? Optional(HttpContext context) => ResolveOptional(context);

    /// <summary>
    /// Возвращает данные аутентифицированного участника для защищённого обработчика.
    /// </summary>
    /// <param name="context">Контекст защищённого HTTP-запроса.</param>
    /// <returns>Подтверждённый участник и его bearer-токен.</returns>
    /// <exception cref="InvalidOperationException">Запрос не содержит подтверждённого участника.</exception>
    public (Actor Actor, string BearerToken) Required(HttpContext context) => ResolveRequired(context);

    /// <summary>
    /// Статическое O(1) извлечение опционального участника из <c>HttpContext.Features</c>.
    /// </summary>
    /// <param name="context">Контекст текущего HTTP-запроса.</param>
    /// <returns>Подтверждённый участник и bearer-токен либо <c>null</c>.</returns>
    public static (Actor Actor, string BearerToken)? ResolveOptional(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Features.Get<IOrderActorFeature>() is { } feature)
        {
            return (feature.Actor, feature.BearerToken);
        }

        if (context.User.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var sub = context.User.FindFirst("sub")?.Value;
        if (string.IsNullOrEmpty(sub) || !Guid.TryParse(sub, out var actorId))
        {
            return null;
        }

        var authorization = context.Request.Headers.Authorization.ToString();
        var token = authorization.Length > 7 ? authorization[7..] : string.Empty;
        return (new Actor(actorId, ActorRole.User), token);
    }

    /// <summary>
    /// Статическое O(1) извлечение обязательного участника из <c>HttpContext.Features</c>.
    /// </summary>
    /// <param name="context">Контекст аутентифицированного HTTP-запроса.</param>
    /// <returns>Подтверждённый участник и его bearer-токен.</returns>
    /// <exception cref="InvalidOperationException">Маршрут вызван без аутентифицированного пользователя.</exception>
    public static (Actor Actor, string BearerToken) ResolveRequired(HttpContext context) =>
        ResolveOptional(context)
        ?? throw new InvalidOperationException("An authenticated Order endpoint requires a principal.");
}
