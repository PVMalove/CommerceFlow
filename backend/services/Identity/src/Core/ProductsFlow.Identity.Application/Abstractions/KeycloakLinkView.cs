namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Доверенная связь доменного пользователя с субъектом Keycloak.</summary>
/// <param name="UserId">Доменный UUID пользователя.</param>
/// <param name="Issuer">Точный HTTPS issuer realm.</param>
/// <param name="Subject">UUID субъекта в Keycloak.</param>
/// <param name="CreatedAt">Время создания привязки.</param>
/// <param name="VerifiedAt">Время последнего подтверждения защищённого атрибута <c>pf_user_id</c> через Admin REST.</param>
public sealed record KeycloakLinkView(
    Guid UserId,
    string Issuer,
    Guid Subject,
    DateTimeOffset CreatedAt,
    DateTimeOffset? VerifiedAt);
