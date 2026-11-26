using FluentValidation;

namespace ProductsFlow.Identity.Application.KeycloakLinks;

/// <summary>Валидатор <see cref="GetKeycloakLinkQuery"/> (Singleton).</summary>
public sealed class GetKeycloakLinkQueryValidator : AbstractValidator<GetKeycloakLinkQuery>
{
    /// <summary>Инициализирует правила валидации запроса привязки Keycloak.</summary>
    public GetKeycloakLinkQueryValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty().WithErrorCode("invalid_actor_id").WithMessage("Идентификатор инициатора обязателен");
        RuleFor(x => x.UserId).NotEmpty().WithErrorCode("invalid_user_id").WithMessage("Идентификатор пользователя обязателен");
    }
}
