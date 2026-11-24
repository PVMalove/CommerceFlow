using CSharpFunctionalExtensions;
using ProductsFlow.Inventory.Application.Errors;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Application.Reservations.Release;

/// <summary>
/// Освобождает подтверждённые строки в стабильном порядке и сохраняет итоговое событие резерва.
/// </summary>
public sealed class ReleaseInventoryReservationCommandHandler
{
    /// <summary>
    /// Освобождает резерв один раз в переданной транзакции; повтор не уменьшает счётчики товара повторно.
    /// </summary>
    /// <param name="command">Заказ и причина освобождения.</param>
    /// <param name="unitOfWork">Транзакция вызывающего транспорта; commit выполняет её владелец.</param>
    /// <param name="cancellationToken">Токен отмены блокировок и записи.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит успех либо ошибку формы команды.</returns>
    /// <exception cref="InvalidOperationException">Подтверждённая строка не соответствует складскому резерву; транзакцию необходимо откатить.</exception>
    public async Task<UnitResult<DomainError>> HandleAsync(
        ReleaseInventoryReservationCommand command,
        IInventoryUnitOfWork unitOfWork,
        CancellationToken cancellationToken = default)
    {
        if (command.OrderId == Guid.Empty || !Enum.IsDefined(command.Reason))
        {
            return UnitResult.Failure(InventoryApplicationErrors.InvalidReservationRequest());
        }

        var reservation = await unitOfWork.Reservations.GetByOrderIdAsync(command.OrderId, cancellationToken);

        if (reservation is null)
        {
            return UnitResult.Success<DomainError>();
        }

        var released = reservation.Release(command.Reason);

        if (released.IsFailure)
        {
            return UnitResult.Success<DomainError>();
        }

        var confirmedLines = reservation.Lines
            .Where(line => line.Status == ReservationLineStatus.Confirmed)
            .OrderBy(line => line.ProductId);

        foreach (var line in confirmedLines)
        {
            var result = await unitOfWork.Inventory.ReleaseAsync(line.ProductId, line.Quantity, cancellationToken);

            if (!result.HasValue || result.Value.IsFailure)
            {
                throw new InvalidOperationException("A confirmed reservation line does not match Inventory counters.");
            }
        }

        await unitOfWork.Reservations.SaveAsync(reservation, cancellationToken);

        return UnitResult.Success<DomainError>();
    }
}
