using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Reconciliation;

/// <summary>Запрос чтения статуса административной сверки Keycloak.</summary>
/// <param name="ActorId">Идентификатор подтверждённого администратора.</param>
/// <param name="UserId">Идентификатор доменного пользователя.</param>
/// <param name="ReconciliationId">Идентификатор операции сверки.</param>
public sealed record GetKeycloakReconciliationQuery(Guid ActorId, Guid UserId, Guid ReconciliationId)
    : IQuery<KeycloakReconciliationView>;
