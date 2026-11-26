using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Reconciliation;

/// <summary>Обработчик запроса <see cref="GetKeycloakReconciliationQuery"/>.</summary>
/// <param name="store">Порт чтения операций сверки Keycloak.</param>
public sealed class GetKeycloakReconciliationQueryHandler(IIdentityKeycloakReconciliationStore store)
    : IQueryHandler<GetKeycloakReconciliationQuery, KeycloakReconciliationView>
{
    /// <inheritdoc />
    public Task<Result<KeycloakReconciliationView, DomainError>> Handle(
        GetKeycloakReconciliationQuery query, CancellationToken cancellationToken) =>
        store.GetReconciliationAsync(query.ActorId, query.UserId, query.ReconciliationId, cancellationToken);
}
