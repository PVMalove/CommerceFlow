using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Порт административного provisioning и чтения доверенных привязок Keycloak.</summary>
public interface IIdentityKeycloakLinkStore
{
    /// <summary>Фиксирует доверенную связь пользователя с субъектом Keycloak.</summary>
    /// <param name="userId">Идентификатор доменного пользователя.</param>
    /// <param name="issuer">Точный issuer realm.</param>
    /// <param name="subject">UUID субъекта в Keycloak.</param>
    /// <param name="actorId">Идентификатор подтверждённого администратора.</param>
    /// <param name="trustedAuthority">Доверенный issuer realm из конфигурации Identity.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Результат provisioning привязки либо ошибка валидации/доступа/конфликта.</returns>
    Task<Result<ProvisionKeycloakLinkView, DomainError>> ProvisionLinkAsync(
        Guid userId, string issuer, Guid subject, Guid actorId, string trustedAuthority,
        CancellationToken cancellationToken = default);

    /// <summary>Читает сохранённую привязку пользователя к Keycloak.</summary>
    /// <param name="actorId">Идентификатор подтверждённого администратора.</param>
    /// <param name="userId">Идентификатор доменного пользователя.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Модель привязки либо ошибка доступа/поиска.</returns>
    Task<Result<KeycloakLinkView, DomainError>> GetLinkAsync(
        Guid actorId, Guid userId, CancellationToken cancellationToken = default);
}
