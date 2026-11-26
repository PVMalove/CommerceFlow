namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Блокирует выдачу токенов и отзывает online/offline сессии одного связанного пользователя.</summary>
public interface IKeycloakAccountRevoker
{
    /// <summary>Возвращает <c>null</c> после успешной блокировки и отзыва либо безопасную причину повтора.</summary>
    /// <param name="issuer">Точный HTTPS issuer realm.</param>
    /// <param name="subject">UUID субъекта в Keycloak.</param>
    /// <param name="userId">Доменный UUID пользователя для сверки атрибута <c>pf_user_id</c>.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>null</c> при успехе или код причины повтора.</returns>
    Task<KeycloakRevocationFailure?> RevokeAsync(string issuer, Guid subject, Guid userId, CancellationToken cancellationToken);
}
