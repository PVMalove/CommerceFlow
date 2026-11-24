using ProductsFlow.Catalog.Application.Authorization;

namespace ProductsFlow.Catalog.Api.Authentication;

/// <summary>
/// Zero-allocation Minimal API биндер опционального вызывающего (<c>readonly record struct</c> + <c>BindAsync</c>)
/// для маршрутов с анонимным доступом и фильтром <see cref="OptionalCatalogAuthenticationFilter"/>.
/// </summary>
/// <param name="Value">Подтверждённый вызывающий либо <c>null</c> для анонимного запроса.</param>
public readonly record struct OptionalActor(CatalogActor? Value)
{
    /// <summary>
    /// Вызывается напрямую скомпилированным <c>RequestDelegate</c> Minimal API для привязки параметра маршрута или поля <c>[AsParameters]</c>.
    /// </summary>
    /// <param name="context">Контекст текущего HTTP-запроса.</param>
    /// <returns>Синхронно завершённый <see cref="ValueTask{TResult}"/> (0 аллокаций <see cref="Task"/>).</returns>
    public static ValueTask<OptionalActor> BindAsync(HttpContext context) =>
        ValueTask.FromResult(new OptionalActor(CatalogActorAccessor.ResolveOptional(context)));

    /// <summary>
    /// Неявное преобразование к опциональному <see cref="CatalogActor"/>.
    /// </summary>
    /// <param name="actor">Привязанная структура опционального вызывающего.</param>
    public static implicit operator CatalogActor?(OptionalActor actor) => actor.Value;
}
