using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.KeycloakLinks;

/// <summary>Команда административного provisioning доверенной привязки пользователя к субъекту Keycloak.</summary>
/// <param name="UserId">Идентификатор доменного пользователя.</param>
/// <param name="Issuer">Issuer realm из запроса.</param>
/// <param name="Subject">UUID субъекта в Keycloak.</param>
/// <param name="ActorId">Идентификатор подтверждённого администратора.</param>
/// <param name="TrustedAuthority">Доверенный issuer realm из конфигурации Identity.</param>
public sealed record ProvisionKeycloakLinkCommand(
    Guid UserId,
    string Issuer,
    Guid Subject,
    Guid ActorId,
    string TrustedAuthority) : ICommand<ProvisionKeycloakLinkView>;
