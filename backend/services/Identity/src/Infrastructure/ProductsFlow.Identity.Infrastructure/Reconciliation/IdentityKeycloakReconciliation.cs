namespace ProductsFlow.Identity.Infrastructure.Reconciliation;

/// <summary>Долговечное представление административной сверки пользователя с Keycloak.</summary>
/// <param name="Id">Идентификатор сверки.</param>
/// <param name="UserId">Идентификатор доменного пользователя.</param>
/// <param name="RequestedAt">Время постановки сверки.</param>
/// <param name="CompletedAt">Время завершения сверки.</param>
/// <param name="Outcome">Итоговый статус сверки (<c>in_sync</c>, <c>revoked</c>, <c>keycloak_disabled_drift</c>).</param>
/// <param name="KeycloakFailure">Безопасный код последней ошибки Admin REST или привязки.</param>
public sealed record IdentityKeycloakReconciliation(
    Guid Id,
    Guid UserId,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt,
    string? Outcome,
    string? KeycloakFailure);
