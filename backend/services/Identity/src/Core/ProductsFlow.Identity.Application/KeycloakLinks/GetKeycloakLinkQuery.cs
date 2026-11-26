using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.KeycloakLinks;

/// <summary>Запрос чтения сохранённой привязки пользователя к субъекту Keycloak.</summary>
/// <param name="ActorId">Идентификатор подтверждённого администратора.</param>
/// <param name="UserId">Идентификатор доменного пользователя.</param>
public sealed record GetKeycloakLinkQuery(Guid ActorId, Guid UserId) : IQuery<KeycloakLinkView>;
