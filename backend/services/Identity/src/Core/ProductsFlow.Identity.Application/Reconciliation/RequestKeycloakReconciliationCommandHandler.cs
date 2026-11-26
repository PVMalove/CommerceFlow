using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Reconciliation;

/// <summary>Обработчик команды <see cref="RequestKeycloakReconciliationCommand"/>.</summary>
/// <param name="store">Порт операций сверки Keycloak.</param>
public sealed class RequestKeycloakReconciliationCommandHandler(IIdentityKeycloakReconciliationStore store)
    : ICommandHandler<RequestKeycloakReconciliationCommand, Guid>
{
    /// <inheritdoc />
    public Task<Result<Guid, DomainError>> Handle(RequestKeycloakReconciliationCommand command, CancellationToken cancellationToken) =>
        store.RequestReconciliationAsync(command.UserId, command.ActorId, cancellationToken);
}
