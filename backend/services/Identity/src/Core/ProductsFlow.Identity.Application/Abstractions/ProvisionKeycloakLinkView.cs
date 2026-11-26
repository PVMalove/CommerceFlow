namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Результат административного provisioning привязки Keycloak.</summary>
/// <param name="Link">Сохранённая привязка.</param>
/// <param name="ReconciliationId">Идентификатор автоматически поставленной или уже ожидающей сверки.</param>
/// <param name="Created"><c>true</c>, если создана новая связь; <c>false</c> при идемпотентном повторе.</param>
public sealed record ProvisionKeycloakLinkView(
    KeycloakLinkView Link,
    Guid? ReconciliationId,
    bool Created);
