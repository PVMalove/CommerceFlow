namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Проверенный снимок состояния профиля пользователя в Keycloak.</summary>
/// <param name="Enabled">Признак активности учётной записи в Keycloak.</param>
public sealed record KeycloakProfileInspection(bool Enabled);
