using System.Diagnostics;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ProductsFlow.Inventory.Application.Reservations.Allocate;
using ProductsFlow.Inventory.Application.Reservations.Release;
using ProductsFlow.Inventory.Application.Reservations.Reserve;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Inventory.Infrastructure.Transactions;
using ProductsFlow.Inventory.Sagas;
using ProductsFlow.Inventory.Worker.Persistence;
using ProductsFlow.Order.Contracts.Sagas;

namespace ProductsFlow.Inventory.Worker;

/// <summary>
/// Выполняет складские команды Order и записывает ответы в транзакцию транспортного inbox.
/// </summary>
public sealed class InventoryOrderSagaConsumer : IConsumer<OrderInventoryCommand>
{
    private readonly InventoryInboxDbContext inbox;
    private readonly PostgresInventoryUnitOfWorkFactory unitOfWorkFactory;
    private readonly ReserveInventoryLinesCommandHandler reserve;
    private readonly AllocateInventoryReservationCommandHandler allocate;
    private readonly ReleaseInventoryReservationCommandHandler release;
    private readonly TimeProvider clock;
    private readonly InventorySagaMetrics? metrics;

    /// <summary>
    /// Подключает транзакцию транспорта и прикладные операции над резервом.
    /// </summary>
    /// <param name="inbox">Контекст, управляемый consumer outbox.</param>
    /// <param name="unitOfWorkFactory">Фабрика областей, присоединяемых к транзакции inbox.</param>
    /// <param name="reserve">Сценарий резервирования строк заказа.</param>
    /// <param name="allocate">Сценарий выделения резерва.</param>
    /// <param name="release">Сценарий освобождения резерва.</param>
    /// <param name="clock">Источник времени для проверки срока резерва.</param>
    /// <param name="metrics">Опциональный сборщик метрик команд саги Inventory.</param>
    public InventoryOrderSagaConsumer(
        InventoryInboxDbContext inbox,
        PostgresInventoryUnitOfWorkFactory unitOfWorkFactory,
        ReserveInventoryLinesCommandHandler reserve,
        AllocateInventoryReservationCommandHandler allocate,
        ReleaseInventoryReservationCommandHandler release,
        TimeProvider clock,
        InventorySagaMetrics? metrics = null)
    {
        this.inbox = inbox;
        this.unitOfWorkFactory = unitOfWorkFactory;
        this.reserve = reserve;
        this.allocate = allocate;
        this.release = release;
        this.clock = clock;
        this.metrics = metrics;
    }

    /// <summary>
    /// Обрабатывает команду в транзакции MassTransit, которая фиксирует складские изменения и ответы атомарно.
    /// </summary>
    /// <param name="context">Сообщение с идентификатором заказа и областью публикации ответов.</param>
    /// <returns>Задача <see cref="Task"/>, завершающаяся после подготовки изменений к фиксации.</returns>
    /// <exception cref="InvalidOperationException">Транспорт не открыл транзакцию либо команда недопустима.</exception>
    public async Task Consume(ConsumeContext<OrderInventoryCommand> context)
    {
        var sw = Stopwatch.StartNew();
        var kindLabel = context.Message.Kind switch
        {
            OrderSagaCommandKind.ReserveInventory => "reserve",
            OrderSagaCommandKind.AllocateInventory => "allocate",
            OrderSagaCommandKind.ReleaseInventory => "release",
            _ => "unknown"
        };

        try
        {
            if (context.Message.CorrelationId == Guid.Empty || context.Message.CompensationVersion < 0)
            {
                throw new InvalidOperationException("Invalid Inventory order ID or compensation version.");
            }

            var transaction = this.inbox.Database.CurrentTransaction
                              ?? throw new InvalidOperationException(
                                  "Inventory commands require a transactional consumer outbox.");

            await using var unitOfWork = await this.unitOfWorkFactory.AttachAsync(
                this.inbox.Database.GetDbConnection(),
                transaction.GetDbTransaction(),
                context.CancellationToken,
                traceContext: Activity.Current?.Id);

            switch (context.Message.Kind)
            {
                case OrderSagaCommandKind.ReserveInventory:
                    var reserveOutcome = await ReserveAsync(context, unitOfWork);
                    sw.Stop();
                    this.metrics?.RecordCommand(kindLabel, reserveOutcome, sw.Elapsed.TotalMilliseconds, context.Message.Lines?.Count());
                    break;

                case OrderSagaCommandKind.AllocateInventory:
                    var allocateOutcome = await AllocateAsync(context, unitOfWork);
                    sw.Stop();
                    this.metrics?.RecordCommand(kindLabel, allocateOutcome, sw.Elapsed.TotalMilliseconds);
                    break;

                case OrderSagaCommandKind.ReleaseInventory:
                    await ReleaseAsync(context, unitOfWork);
                    sw.Stop();
                    this.metrics?.RecordCommand(kindLabel, "success", sw.Elapsed.TotalMilliseconds);
                    break;

                default:
                    throw new InvalidOperationException("Unsupported Inventory operation.");
            }
        }
        catch
        {
            sw.Stop();
            this.metrics?.RecordCommand(kindLabel, "failure", sw.Elapsed.TotalMilliseconds, context.Message.Lines?.Count());
            throw;
        }
    }

    private async Task<string> ReserveAsync(ConsumeContext<OrderInventoryCommand> context, IInventoryUnitOfWork unitOfWork)
    {
        var message = context.Message;
        if (message.Lines is null || message.Lines.Any(line => line is null))
        {
            throw new InvalidOperationException("Inventory reservation requires an array of order lines.");
        }

        var lines = message.Lines.Select(line => new ReservationLineRequest(line.ProductId, line.Quantity)).ToArray();
        var result = await this.reserve.HandleAsync(
            new ReserveInventoryLinesCommand(message.CorrelationId, lines), unitOfWork, context.CancellationToken);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error.Code);
        }

        var reservation =
            await unitOfWork.Reservations.GetByOrderIdAsync(message.CorrelationId, context.CancellationToken)
            ?? throw new InvalidOperationException("Inventory reservation was not persisted.");

        var confirmed = Array.Empty<Guid>();
        if (reservation.Status == ReservationStatus.Allocated ||
            (reservation.Status == ReservationStatus.Active && reservation.ExpiresAt > this.clock.GetUtcNow()))
        {
            confirmed = reservation.Lines.Where(line => line.Status == ReservationLineStatus.Confirmed)
                .Select(line => line.ProductId).Distinct().ToArray();
        }

        await context.Publish(new OrderInventoryReserved(message.CorrelationId, confirmed), context.CancellationToken);
        return confirmed.Length < lines.Length ? "partial" : "success";
    }

    private async Task<string> AllocateAsync(ConsumeContext<OrderInventoryCommand> context, IInventoryUnitOfWork unitOfWork)
    {
        var orderId = context.Message.CorrelationId;
        var reservation = await unitOfWork.Reservations.GetByOrderIdAsync(orderId, context.CancellationToken);

        if (reservation is { Status: ReservationStatus.Active } && reservation.ExpiresAt > this.clock.GetUtcNow())
        {
            var result = await this.allocate.HandleAsync(
                new AllocateInventoryReservationCommand(orderId), unitOfWork, context.CancellationToken);
            if (result.IsFailure)
            {
                throw new InvalidOperationException(result.Error.Code);
            }
        }
        else if (reservation is not { Status: ReservationStatus.Allocated })
        {
            return "skipped";
        }

        await context.Publish(new OrderInventoryAllocated(orderId), context.CancellationToken);
        return "success";
    }

    private async Task ReleaseAsync(ConsumeContext<OrderInventoryCommand> context, IInventoryUnitOfWork unitOfWork)
    {
        var message = context.Message;
        var result = await this.release.HandleAsync(
            new ReleaseInventoryReservationCommand(message.CorrelationId, ReservationReleaseReason.Manual),
            unitOfWork, context.CancellationToken);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error.Code);
        }

        await context.Publish(
            new OrderInventoryReleased(message.CorrelationId, message.CompensationVersion), context.CancellationToken);
    }
}
