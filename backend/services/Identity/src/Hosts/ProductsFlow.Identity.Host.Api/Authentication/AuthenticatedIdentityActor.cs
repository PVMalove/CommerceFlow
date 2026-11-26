namespace ProductsFlow.Identity.Host.Api.Authentication;

/// <summary>
/// Zero-alloc параметр Minimal API (<c>readonly record struct</c> + <c>BindAsync</c>), извлекающий <see cref="ActorId"/>
/// напрямую из <see cref="HttpContext.Features"/> за O(1) без <c>IHttpContextAccessor</c>.
/// </summary>
/// <param name="ActorId">Подтверждённый доменный UUID субъекта.</param>
public readonly record struct AuthenticatedIdentityActor(Guid ActorId)
{
    /// <summary>Привязывает подтверждённого субъекта из <see cref="HttpContext.Features"/>.</summary>
    /// <param name="context">Текущий HTTP-контекст.</param>
    /// <returns>Значимый <see cref="AuthenticatedIdentityActor"/>.</returns>
    /// <exception cref="InvalidOperationException">Эндпоинт вызван без аутентификации <see cref="IdentityBearerHandler"/>.</exception>
    public static ValueTask<AuthenticatedIdentityActor> BindAsync(HttpContext context)
    {
        var feature = context.Features.Get<IIdentityActorFeature>()
            ?? throw new InvalidOperationException("AuthenticatedIdentityActor requires authenticated Bearer request.");

        return ValueTask.FromResult(new AuthenticatedIdentityActor(feature.ActorId));
    }
}
