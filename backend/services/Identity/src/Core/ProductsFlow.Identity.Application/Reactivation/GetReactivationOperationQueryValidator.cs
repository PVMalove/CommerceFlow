using FluentValidation;

namespace ProductsFlow.Identity.Application.Reactivation;

/// <summary>Валидатор <see cref="GetReactivationOperationQuery"/> (Singleton).</summary>
public sealed class GetReactivationOperationQueryValidator : AbstractValidator<GetReactivationOperationQuery>
{
    /// <summary>Инициализирует правила валидации запроса операции реактивации.</summary>
    public GetReactivationOperationQueryValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty().WithErrorCode("invalid_actor_id").WithMessage("Идентификатор инициатора обязателен");
        RuleFor(x => x.UserId).NotEmpty().WithErrorCode("invalid_user_id").WithMessage("Идентификатор пользователя обязателен");
        RuleFor(x => x.OperationId).NotEmpty().WithErrorCode("invalid_operation_id").WithMessage("Идентификатор операции обязателен");
    }
}
