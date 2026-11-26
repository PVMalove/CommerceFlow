using FluentValidation;

namespace ProductsFlow.Identity.Application.Deactivation;

/// <summary>Валидатор <see cref="GetDeactivationOperationQuery"/> (Singleton).</summary>
public sealed class GetDeactivationOperationQueryValidator : AbstractValidator<GetDeactivationOperationQuery>
{
    /// <summary>Инициализирует правила валидации запроса операции деактивации.</summary>
    public GetDeactivationOperationQueryValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty().WithErrorCode("invalid_actor_id").WithMessage("Идентификатор инициатора обязателен");
        RuleFor(x => x.UserId).NotEmpty().WithErrorCode("invalid_user_id").WithMessage("Идентификатор пользователя обязателен");
        RuleFor(x => x.OperationId).NotEmpty().WithErrorCode("invalid_operation_id").WithMessage("Идентификатор операции обязателен");
    }
}
