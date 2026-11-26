using FluentValidation;

namespace ProductsFlow.Identity.Application.Reconciliation;

/// <summary>Валидатор <see cref="RequestKeycloakReconciliationCommand"/> (Singleton).</summary>
public sealed class RequestKeycloakReconciliationCommandValidator : AbstractValidator<RequestKeycloakReconciliationCommand>
{
    /// <summary>Инициализирует правила валидации команды одиночной сверки.</summary>
    public RequestKeycloakReconciliationCommandValidator()
    {
        RuleFor(x => x.UserId).NotEmpty().WithErrorCode("invalid_user_id").WithMessage("Идентификатор пользователя обязателен");
        RuleFor(x => x.ActorId).NotEmpty().WithErrorCode("invalid_actor_id").WithMessage("Идентификатор инициатора обязателен");
    }
}
