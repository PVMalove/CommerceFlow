using CSharpFunctionalExtensions;
using FluentValidation;
using ProductsFlow.Inventory.Domain.Services;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Inventory.Application.Reservations.Expire;

/// <summary>
/// Команда пакетного освобождения просроченных активных резервов по TTL (<c>FOR UPDATE SKIP LOCKED</c>).
/// </summary>
/// <param name="BatchLimit">Максимальное число резервов за один цикл обработки (1..500).</param>
public sealed record ExpireReservationsCommand(int BatchLimit = 50) : ICommand<ExpireReservationsResult>;

/// <summary>
/// Результат одного цикла фонового TTL-освобождения резервов.
/// </summary>
/// <param name="ExpiredCount">Количество освобождённых просроченных резервов.</param>
/// <param name="ReleasedLinesCount">Количество возвращённых в доступный остаток товарных строк.</param>
public sealed record ExpireReservationsResult(int ExpiredCount, int ReleasedLinesCount);

/// <summary>
/// <c>Singleton</c>-валидатор команды <see cref="ExpireReservationsCommand"/>.
/// </summary>
public sealed class ExpireReservationsCommandValidator : AbstractValidator<ExpireReservationsCommand>
{
    /// <summary>
    /// Проверяет допустимый размер пакета (1..500).
    /// </summary>
    public ExpireReservationsCommandValidator()
    {
        RuleFor(x => x.BatchLimit)
            .InclusiveBetween(1, 500)
            .WithDomainError(DomainError.Validation("invalid_batch_limit",
                "Размер пакета TTL-очистки должен быть от 1 до 500", "batch_limit"));
    }
}

/// <summary>
/// Обработчик пакетного освобождения просроченных активных резервов в одной ACID-транзакции PostgreSQL.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика транзакций Inventory.</param>
/// <param name="clock">Источник времени UTC.</param>
public sealed class ExpireReservationsCommandHandler(
    IInventoryUnitOfWorkFactory unitOfWorkFactory,
    TimeProvider clock)
    : ICommandHandler<ExpireReservationsCommand, ExpireReservationsResult>
{
    /// <inheritdoc />
    public async Task<Result<ExpireReservationsResult, DomainError>> Handle(
        ExpireReservationsCommand command,
        CancellationToken cancellationToken)
    {
        var nowUtc = clock.GetUtcNow();
        await using var unitOfWork = await unitOfWorkFactory.BeginAsync(cancellationToken);

        var claimed = await unitOfWork.Reservations.ClaimExpiredAsync(nowUtc, command.BatchLimit, cancellationToken);
        if (claimed.Count == 0)
        {
            return Result.Success<ExpireReservationsResult, DomainError>(new ExpireReservationsResult(0, 0));
        }

        var expiredCount = 0;
        var releasedLinesCount = 0;

        foreach (var reservation in claimed)
        {
            if (!ReservationLifecyclePolicy.ShouldExpire(reservation, nowUtc))
            {
                continue;
            }

            var released = reservation.Release(ReservationReleaseReason.Expired, nowUtc);
            if (released.IsFailure)
            {
                continue;
            }

            foreach (var line in ReservationLifecyclePolicy.BuildOrderedReleasePlan(reservation))
            {
                var stockResult = await unitOfWork.Inventory.ReleaseAsync(line.ProductId, line.Quantity, cancellationToken);
                if (!stockResult.HasValue || stockResult.Value.IsFailure)
                {
                    throw new InvalidOperationException(
                        $"Failed to release expired reservation line for product {line.ProductId:D}.");
                }

                releasedLinesCount++;
            }

            await unitOfWork.Reservations.SaveAsync(reservation, cancellationToken);
            expiredCount++;
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return Result.Success<ExpireReservationsResult, DomainError>(
            new ExpireReservationsResult(expiredCount, releasedLinesCount));
    }
}
