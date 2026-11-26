namespace ProductsFlow.Identity.Infrastructure.Reactivation;

/// <summary>Долговечное представление административной операции согласованной реактивации.</summary>
/// <param name="Id">Идентификатор операции.</param>
/// <param name="UserId">Идентификатор профиля.</param>
/// <param name="RequestedAt">Время принятия запроса.</param>
/// <param name="CompletedAt">Время финального коммита и активации в Identity.</param>
/// <param name="KeycloakEnabledAt">Время записи подтверждения включения профиля в Keycloak.</param>
/// <param name="KeycloakFailure">Безопасный код последней ошибки Keycloak.</param>
public sealed record IdentityReactivationOperation(
    Guid Id,
    Guid UserId,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? KeycloakEnabledAt,
    string? KeycloakFailure);
