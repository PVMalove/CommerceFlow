using FluentValidation;

namespace ProductsFlow.Identity.Application.Deactivation;

/// <summary>Валидатор <see cref="RequestDeactivationCommand"/> (Singleton).</summary>
public sealed class RequestDeactivationCommandValidator : AbstractValidator<RequestDeactivationCommand>
{
    /// <summary>Инициализирует правила валидации команды деактивации.</summary>
    public RequestDeactivationCommandValidator()
    {
        RuleFor(x => x.UserId).NotEmpty().WithErrorCode("invalid_user_id").WithMessage("Идентификатор пользователя обязателен");
        RuleFor(x => x.ActorId).NotEmpty().WithErrorCode("invalid_actor_id").WithMessage("Идентификатор инициатора обязателен");
    }
}
