namespace ProductsFlow.Identity.Host.Api.Authentication;

/// <summary>Реализация <see cref="IIdentityActorFeature"/>, записываемая один раз в <see cref="IdentityBearerHandler"/>.</summary>
/// <param name="ActorId">Подтверждённый доменный UUID субъекта.</param>
public sealed record IdentityActorFeature(Guid ActorId) : IIdentityActorFeature;
