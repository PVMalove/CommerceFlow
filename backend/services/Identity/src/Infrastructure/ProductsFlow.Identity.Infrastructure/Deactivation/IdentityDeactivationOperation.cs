namespace ProductsFlow.Identity.Infrastructure.Deactivation;

/// <summary>Долговечное представление административной операции деактивации.</summary>
/// <param name="Id">Идентификатор операции.</param>
/// <param name="UserId">Идентификатор профиля.</param>
/// <param name="RequestedAt">Время принятия запроса.</param>
/// <param name="CompletedAt">Время финального коммита.</param>
/// <param name="CatalogCommittedAt">Время записи подтверждения барьера Catalog в Identity.</param>
/// <param name="KeycloakRevokedAt">Время записи подтверждения блокировки и отзыва сессий.</param>
/// <param name="KeycloakFailure">Безопасный код последней ошибки Keycloak.</param>
public sealed record IdentityDeactivationOperation(
    Guid Id,
    Guid UserId,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CatalogCommittedAt,
    DateTimeOffset? KeycloakRevokedAt,
    string? KeycloakFailure);
