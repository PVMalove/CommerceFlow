using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Inventory.Application.Errors;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Application.Reservations.Reserve;

/// <summary>
/// Резервирует строки в стабильном порядке блокировок и компенсирует проигравшую вставку резерва.
/// </summary>
public sealed class ReserveInventoryLinesCommandHandler
{
    private readonly InventoryReservationOptions options;
    private readonly TimeProvider clock;

    /// <summary>
    /// Принимает срок резерва и внедряемые часы.
    /// </summary>
    /// <param name="options">Проверенные параметры срока действия.</param>
    /// <param name="clock">Источник времени создания резерва.</param>
    public ReserveInventoryLinesCommandHandler(IOptions<InventoryReservationOptions> options, TimeProvider clock)
    {
        this.options = options.Value;
        this.clock = clock;
    }

    /// <summary>
    /// Создаёт резерв в переданной транзакции; повтор заказа не меняет остатки и не создаёт новых событий.
    /// </summary>
    /// <param name="command">Заказ и требуемые количества.</param>
    /// <param name="unitOfWork">Общая транзакция остатков, резерва и outbox; commit выполняет вызывающий транспорт.</param>
    /// <param name="cancellationToken">Токен отмены чтения, блокировок и записи.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит успех, включая частичную доступность, либо ошибку формы команды.</returns>
    /// <exception cref="InvalidOperationException">Не удалось отменить собственные изменения после конкурентной вставки; вызывающий должен откатить транзакцию.</exception>
    public async Task<UnitResult<DomainError>> HandleAsync(
        ReserveInventoryLinesCommand command,
        IInventoryUnitOfWork unitOfWork,
        CancellationToken cancellationToken = default)
    {
        if (command.OrderId == Guid.Empty || command.Lines is null)
        {
            return UnitResult.Failure(InventoryApplicationErrors.InvalidReservationRequest());
        }

        var requests = command.Lines.ToArray();

        if (requests.Any(line => line is null || line.ProductId == Guid.Empty || line.Quantity <= 0))
        {
            return UnitResult.Failure(InventoryApplicationErrors.InvalidReservationRequest());
        }

        var existing = await unitOfWork.Reservations.GetByOrderIdAsync(command.OrderId, cancellationToken);

        if (existing is not null)
        {
            return UnitResult.Success<DomainError>();
        }

        var lines = new List<ReservationLine>(requests.Length);

        foreach (var request in requests.OrderBy(line => line.ProductId))
        {
            var result =
                await unitOfWork.Inventory.ReserveAsync(request.ProductId, request.Quantity, cancellationToken);
            var status = ReservationLineStatus.Unavailable;

            if (result.HasValue && result.Value.IsSuccess)
            {
                status = ReservationLineStatus.Confirmed;
            }

            var line = ReservationLine.Create(Guid.NewGuid(), request.ProductId, request.Quantity, status);

            if (line.IsFailure)
            {
                return UnitResult.Failure(line.Error);
            }

            lines.Add(line.Value);
        }

        var reservation = Reservation.Create(
            command.OrderId, lines, this.options.TimeToLiveMinutes, this.clock.GetUtcNow());

        if (await unitOfWork.Reservations.TryCreateAsync(reservation, cancellationToken))
        {
            return UnitResult.Success<DomainError>();
        }

        await UndoOwnReservationAsync(lines, unitOfWork, cancellationToken);

        return UnitResult.Success<DomainError>();
    }

    private async Task UndoOwnReservationAsync(
        IEnumerable<ReservationLine> lines,
        IInventoryUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
    {
        foreach (var line in lines)
        {
            if (line.Status != ReservationLineStatus.Confirmed)
            {
                continue;
            }

            var result = await unitOfWork.Inventory.ReleaseAsync(line.ProductId, line.Quantity, cancellationToken);

            if (!result.HasValue || result.Value.IsFailure)
            {
                throw new InvalidOperationException("Failed to compensate a competing Inventory reservation.");
            }
        }
    }
}
