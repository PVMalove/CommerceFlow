using FluentValidation;

namespace ProductsFlow.Identity.Application.Reactivation;

/// <summary>Валидатор <see cref="RequestReactivationCommand"/> (Singleton).</summary>
public sealed class RequestReactivationCommandValidator : AbstractValidator<RequestReactivationCommand>
{
    /// <summary>Инициализирует правила валидации команды реактивации.</summary>
    public RequestReactivationCommandValidator()
    {
        RuleFor(x => x.UserId).NotEmpty().WithErrorCode("invalid_user_id").WithMessage("Идентификатор пользователя обязателен");
        RuleFor(x => x.ActorId).NotEmpty().WithErrorCode("invalid_actor_id").WithMessage("Идентификатор инициатора обязателен");
    }
}
