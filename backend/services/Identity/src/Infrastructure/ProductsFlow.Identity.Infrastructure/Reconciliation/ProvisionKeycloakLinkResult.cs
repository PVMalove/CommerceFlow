namespace ProductsFlow.Identity.Infrastructure.Reconciliation;

/// <summary>Результат административного provisioning привязки Keycloak.</summary>
/// <param name="Link">Сохранённая привязка.</param>
/// <param name="ReconciliationId">Идентификатор автоматически поставленной или уже ожидающей сверки, если нет активной операции жизненного цикла.</param>
/// <param name="Created"><c>true</c>, если создана новая связь; <c>false</c> при идемпотентном повторе.</param>
public sealed record ProvisionKeycloakLinkResult(
    IdentityKeycloakLink Link,
    Guid? ReconciliationId,
    bool Created);
