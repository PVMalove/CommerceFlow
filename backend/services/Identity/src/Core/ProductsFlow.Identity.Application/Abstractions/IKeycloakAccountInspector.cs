namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Проверяет привязку <c>pf_user_id</c> и состояние учётной записи в Keycloak без её изменения.</summary>
public interface IKeycloakAccountInspector
{
    /// <summary>Возвращает проверенный снимок профиля либо безопасную причину повтора.</summary>
    /// <param name="issuer">Точный HTTPS issuer realm.</param>
    /// <param name="subject">UUID субъекта в Keycloak.</param>
    /// <param name="userId">Доменный UUID пользователя для сверки атрибута <c>pf_user_id</c>.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Кортеж снимка профиля и опциональной ошибки.</returns>
    Task<(KeycloakProfileInspection? Profile, KeycloakRevocationFailure? Failure)> InspectAsync(
        string issuer, Guid subject, Guid userId, CancellationToken cancellationToken);
}
