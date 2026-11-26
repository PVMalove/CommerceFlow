using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.KeycloakLinks;

/// <summary>Обработчик команды <see cref="ProvisionKeycloakLinkCommand"/>.</summary>
/// <param name="store">Порт управления привязками Keycloak.</param>
public sealed class ProvisionKeycloakLinkCommandHandler(IIdentityKeycloakLinkStore store)
    : ICommandHandler<ProvisionKeycloakLinkCommand, ProvisionKeycloakLinkView>
{
    /// <inheritdoc />
    public Task<Result<ProvisionKeycloakLinkView, DomainError>> Handle(
        ProvisionKeycloakLinkCommand command, CancellationToken cancellationToken) =>
        store.ProvisionLinkAsync(command.UserId, command.Issuer, command.Subject, command.ActorId,
            command.TrustedAuthority, cancellationToken);
}
