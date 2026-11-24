using ProductsFlow.Catalog.Application.Authorization;

namespace ProductsFlow.Catalog.Api.Authentication;

/// <summary>
/// Извлекает вызывающего из <see cref="ICatalogActorFeature"/> (O(1) fast path, без аллокаций и повторного парсинга),
/// с прозрачным fallback на <c>ClaimsPrincipal</c> для модульных тестов без запуска <see cref="CatalogBearerHandler"/>.
/// </summary>
public sealed class CatalogActorAccessor
{
    /// <summary>
    /// Возвращает вызывающего либо <c>null</c> для анонимного запроса (экземплярный фасад для gRPC и DI).
    /// </summary>
    /// <param name="context">Контекст после middleware аутентификации.</param>
    /// <returns>Подтверждённый вызывающий либо <c>null</c>.</returns>
    public CatalogActor? Optional(HttpContext context) => ResolveOptional(context);

    /// <summary>
    /// Возвращает вызывающего для защищённого обработчика (экземплярный фасад для gRPC и DI).
    /// </summary>
    /// <param name="context">Контекст защищённого запроса.</param>
    /// <returns>Подтверждённый вызывающий.</returns>
    /// <exception cref="InvalidOperationException">Обработчик вызван без аутентифицированного пользователя.</exception>
    public CatalogActor Required(HttpContext context) => ResolveRequired(context);

    /// <summary>
    /// Статическое O(1) извлечение опционального вызывающего из <c>HttpContext.Features</c> (используется в <see cref="OptionalActor.BindAsync"/>).
    /// </summary>
    /// <param name="context">Контекст текущего HTTP-запроса.</param>
    /// <returns>Подтверждённый вызывающий либо <c>null</c>.</returns>
    public static CatalogActor? ResolveOptional(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Features.Get<ICatalogActorFeature>() is { } feature)
        {
            return feature.Actor;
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
        return new CatalogActor(actorId, token);
    }

    /// <summary>
    /// Статическое O(1) извлечение обязательного вызывающего из <c>HttpContext.Features</c> (используется в <see cref="AuthenticatedActor.BindAsync"/>).
    /// </summary>
    /// <param name="context">Контекст аутентифицированного HTTP-запроса.</param>
    /// <returns>Подтверждённый вызывающий.</returns>
    /// <exception cref="InvalidOperationException">Маршрут вызван без аутентифицированного пользователя.</exception>
    public static CatalogActor ResolveRequired(HttpContext context) =>
        ResolveOptional(context)
        ?? throw new InvalidOperationException("An authenticated Catalog endpoint requires a principal.");
}
