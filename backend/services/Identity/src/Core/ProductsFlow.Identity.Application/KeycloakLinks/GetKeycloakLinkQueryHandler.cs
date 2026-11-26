using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.KeycloakLinks;

/// <summary>Обработчик запроса <see cref="GetKeycloakLinkQuery"/>.</summary>
/// <param name="store">Порт чтения привязок Keycloak.</param>
public sealed class GetKeycloakLinkQueryHandler(IIdentityKeycloakLinkStore store)
    : IQueryHandler<GetKeycloakLinkQuery, KeycloakLinkView>
{
    /// <inheritdoc />
    public Task<Result<KeycloakLinkView, DomainError>> Handle(GetKeycloakLinkQuery query, CancellationToken cancellationToken) =>
        store.GetLinkAsync(query.ActorId, query.UserId, cancellationToken);
}
