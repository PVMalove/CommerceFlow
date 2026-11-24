using ProductsFlow.Catalog.Application.Authorization;

namespace ProductsFlow.Catalog.Api.Authentication;

/// <summary>
/// Zero-allocation Minimal API биндер аутентифицированного вызывающего (<c>readonly record struct</c> + <c>BindAsync</c>).
/// Извлекает <see cref="CatalogActor"/> за O(1) из <c>HttpContext.Features</c> (без <c>IHttpContextAccessor</c> / <c>AsyncLocal</c>
/// и без повторного <c>FindFirst("sub")</c> / <c>Guid.Parse</c>).
/// </summary>
/// <param name="Value">Подтверждённый вызывающий защищённого маршрута.</param>
public readonly record struct AuthenticatedActor(CatalogActor Value)
{
    /// <summary>
    /// Вызывается напрямую скомпилированным <c>RequestDelegate</c> Minimal API для привязки параметра маршрута или поля <c>[AsParameters]</c>.
    /// </summary>
    /// <param name="context">Контекст аутентифицированного HTTP-запроса.</param>
    /// <returns>Синхронно завершённый <see cref="ValueTask{TResult}"/> (0 аллокаций <see cref="Task"/>).</returns>
    public static ValueTask<AuthenticatedActor> BindAsync(HttpContext context) =>
        ValueTask.FromResult(new AuthenticatedActor(CatalogActorAccessor.ResolveRequired(context)));

    /// <summary>
    /// Неявное преобразование к доменному <see cref="CatalogActor"/> для чистого вызова <c>request.ToCommand(actor)</c>.
    /// </summary>
    /// <param name="actor">Привязанная структура вызывающего.</param>
    public static implicit operator CatalogActor(AuthenticatedActor actor) => actor.Value;
}
