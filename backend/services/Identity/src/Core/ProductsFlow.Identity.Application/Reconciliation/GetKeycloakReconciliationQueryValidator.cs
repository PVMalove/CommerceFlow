using FluentValidation;

namespace ProductsFlow.Identity.Application.Reconciliation;

/// <summary>Валидатор <see cref="GetKeycloakReconciliationQuery"/> (Singleton).</summary>
public sealed class GetKeycloakReconciliationQueryValidator : AbstractValidator<GetKeycloakReconciliationQuery>
{
    /// <summary>Инициализирует правила валидации запроса статуса сверки.</summary>
    public GetKeycloakReconciliationQueryValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty().WithErrorCode("invalid_actor_id").WithMessage("Идентификатор инициатора обязателен");
        RuleFor(x => x.UserId).NotEmpty().WithErrorCode("invalid_user_id").WithMessage("Идентификатор пользователя обязателен");
        RuleFor(x => x.ReconciliationId).NotEmpty().WithErrorCode("invalid_reconciliation_id").WithMessage("Идентификатор сверки обязателен");
    }
}
