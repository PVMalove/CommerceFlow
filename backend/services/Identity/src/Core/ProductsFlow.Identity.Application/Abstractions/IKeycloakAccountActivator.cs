namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Включает профиль связанного пользователя в Keycloak после проверки защищённой привязки.</summary>
public interface IKeycloakAccountActivator
{
    /// <summary>Возвращает <c>null</c> после успешного включения профиля либо безопасную причину повтора.</summary>
    /// <param name="issuer">Точный HTTPS issuer realm.</param>
    /// <param name="subject">UUID субъекта в Keycloak.</param>
    /// <param name="userId">Доменный UUID пользователя для сверки атрибута <c>pf_user_id</c>.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>null</c> при успехе или код причины повтора.</returns>
    Task<KeycloakRevocationFailure?> EnableAsync(string issuer, Guid subject, Guid userId, CancellationToken cancellationToken);
}
