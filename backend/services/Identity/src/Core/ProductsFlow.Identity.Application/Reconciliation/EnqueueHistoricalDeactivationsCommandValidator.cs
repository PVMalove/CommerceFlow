using FluentValidation;

namespace ProductsFlow.Identity.Application.Reconciliation;

/// <summary>Валидатор <see cref="EnqueueHistoricalDeactivationsCommand"/> (Singleton).</summary>
public sealed class EnqueueHistoricalDeactivationsCommandValidator : AbstractValidator<EnqueueHistoricalDeactivationsCommand>
{
    /// <summary>Максимально допустимый размер пакета исторических сверок.</summary>
    public const int MaxBatchLimit = 500;

    /// <summary>Инициализирует правила валидации команды пакетной сверки.</summary>
    public EnqueueHistoricalDeactivationsCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty().WithErrorCode("invalid_actor_id").WithMessage("Идентификатор инициатора обязателен");
        RuleFor(x => x.Limit)
            .InclusiveBetween(1, MaxBatchLimit)
            .WithErrorCode("invalid_reconciliation_limit")
            .WithMessage($"Лимит должен быть в диапазоне 1..{MaxBatchLimit}");
    }
}
