using FluentValidation;

namespace ProductsFlow.Identity.Application.KeycloakLinks;

/// <summary>Валидатор <see cref="ProvisionKeycloakLinkCommand"/> (Singleton).</summary>
public sealed class ProvisionKeycloakLinkCommandValidator : AbstractValidator<ProvisionKeycloakLinkCommand>
{
    /// <summary>Инициализирует правила валидации команды provisioning привязки Keycloak.</summary>
    public ProvisionKeycloakLinkCommandValidator()
    {
        RuleFor(x => x.UserId).NotEmpty().WithErrorCode("invalid_user_id").WithMessage("Идентификатор пользователя обязателен");
        RuleFor(x => x.ActorId).NotEmpty().WithErrorCode("invalid_actor_id").WithMessage("Идентификатор инициатора обязателен");
        RuleFor(x => x.Subject).NotEmpty().WithErrorCode("invalid_keycloak_link").WithMessage("Требуется доверенный issuer realm и непустой UUID субъекта");
        RuleFor(x => x.Issuer)
            .NotEmpty()
            .Must((command, issuer) =>
                !string.IsNullOrWhiteSpace(command.TrustedAuthority)
                && string.Equals(issuer, command.TrustedAuthority, StringComparison.Ordinal))
            .WithErrorCode("invalid_keycloak_link")
            .WithMessage("Требуется доверенный issuer realm и непустой UUID субъекта");
    }
}
