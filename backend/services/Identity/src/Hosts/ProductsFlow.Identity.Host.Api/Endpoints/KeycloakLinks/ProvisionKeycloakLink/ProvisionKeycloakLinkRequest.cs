namespace ProductsFlow.Identity.Host.Api.Endpoints.KeycloakLinks.ProvisionKeycloakLink;

/// <summary>Входной HTTP DTO для <c>PUT /api/v1/users/{userId}/keycloak-link</c>.</summary>
/// <param name="Issuer">Точный HTTPS issuer realm.</param>
/// <param name="Subject">UUID субъекта в Keycloak.</param>
public sealed record ProvisionKeycloakLinkRequest(string? Issuer, Guid Subject);
