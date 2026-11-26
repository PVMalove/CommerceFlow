using ProductsFlow.Kernel.Platform.Security;

namespace ProductsFlow.Order.Host.Api.Authentication;

/// <summary>
/// Per-request фича <c>HttpContext.Features</c>, хранящая подтверждённого участника <see cref="Actor"/>
/// и его bearer-токен после верификации JWT в <see cref="OrderBearerHandler"/> (O(1) доступ без <c>IHttpContextAccessor</c>).
/// </summary>
public interface IOrderActorFeature
{
    /// <summary>
    /// Подтверждённый участник текущего HTTP-запроса.
    /// </summary>
    Actor Actor
    {
        get;
    }

    /// <summary>
    /// Исходный bearer-токен покупателя для межсервисного вызова котировки Catalog.
    /// </summary>
    string BearerToken
    {
        get;
    }
}

internal sealed class OrderActorFeature(Actor actor, string bearerToken) : IOrderActorFeature
{
    public Actor Actor
    {
        get;
    } = actor;

    public string BearerToken
    {
        get;
    } = bearerToken;
}
