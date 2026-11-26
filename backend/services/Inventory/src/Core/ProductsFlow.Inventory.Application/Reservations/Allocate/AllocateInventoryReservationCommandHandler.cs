using CSharpFunctionalExtensions;
using ProductsFlow.Inventory.Application.Errors;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Application.Reservations.Allocate;

/// <summary>
/// Переводит активный резерв в выделенный, сохраняя уже занятое количество товара.
/// </summary>
public sealed class AllocateInventoryReservationCommandHandler
{
    private readonly TimeProvider clock;

    /// <summary>
    /// Создаёт обработчик выделения резерва с источником времени для проверки TTL и метки события.
    /// </summary>
    /// <param name="clock">Источник времени UTC (по умолчанию <see cref="TimeProvider.System"/>).</param>
    public AllocateInventoryReservationCommandHandler(TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Выделяет резерв в переданной транзакции; отсутствующий или уже обработанный резерв даёт успешный no-op.
    /// </summary>
    /// <param name="command">Идентификатор заказа.</param>
    /// <param name="unitOfWork">Транзакция вызывающего транспорта; метод не выполняет commit.</param>
    /// <param name="cancellationToken">Токен отмены чтения и сохранения.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит успех либо ошибку идентификатора заказа.</returns>
    public async Task<UnitResult<DomainError>> HandleAsync(
        AllocateInventoryReservationCommand command,
        IInventoryUnitOfWork unitOfWork,
        CancellationToken cancellationToken = default)
    {
        if (command.OrderId == Guid.Empty)
        {
            return UnitResult.Failure(InventoryApplicationErrors.InvalidReservationRequest());
        }

        var reservation = await unitOfWork.Reservations.GetByOrderIdAsync(command.OrderId, cancellationToken);

        if (reservation is null)
        {
            return UnitResult.Success<DomainError>();
        }

        var result = reservation.Allocate(clock.GetUtcNow());

        if (result.IsFailure)
        {
            return UnitResult.Success<DomainError>();
        }

        await unitOfWork.Reservations.SaveAsync(reservation, cancellationToken);

        return UnitResult.Success<DomainError>();
    }
}
