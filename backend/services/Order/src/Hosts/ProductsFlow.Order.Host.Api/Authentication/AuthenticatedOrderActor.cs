using ProductsFlow.Kernel.Platform.Security;

namespace ProductsFlow.Order.Host.Api.Authentication;

/// <summary>
/// Zero-allocation Minimal API биндер аутентифицированного участника (<c>readonly record struct</c> + <c>BindAsync</c>).
/// Извлекает <see cref="Actor"/> и bearer-токен за O(1) из <c>HttpContext.Features</c>
/// без <c>IHttpContextAccessor</c> (<c>AsyncLocal&lt;T&gt;</c>) и без повторного разбора JWT claims.
/// </summary>
/// <param name="Actor">Подтверждённый субъект защищённого маршрута.</param>
/// <param name="BearerToken">Исходный bearer-токен запроса (не подлежит журналированию).</param>
public readonly record struct AuthenticatedOrderActor(Actor Actor, string BearerToken)
{
    /// <summary>
    /// Вызывается напрямую скомпилированным <c>RequestDelegate</c> Minimal API для привязки параметра маршрута.
    /// </summary>
    /// <param name="context">Контекст аутентифицированного HTTP-запроса.</param>
    /// <returns>Синхронно завершённый <see cref="ValueTask{TResult}"/> (0 аллокаций <see cref="Task"/>).</returns>
    public static ValueTask<AuthenticatedOrderActor> BindAsync(HttpContext context)
    {
        var (actor, token) = OrderActorAccessor.ResolveRequired(context);
        return ValueTask.FromResult(new AuthenticatedOrderActor(actor, token));
    }

    /// <summary>
    /// Неявное преобразование к доменному <see cref="Actor"/> для чистого построения CQRS-команд и запросов.
    /// </summary>
    /// <param name="authenticated">Привязанная структура аутентифицированного участника.</param>
    public static implicit operator Actor(AuthenticatedOrderActor authenticated) => authenticated.Actor;
}
