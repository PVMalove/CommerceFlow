using CSharpFunctionalExtensions;
using ProductsFlow.Inventory.Application.Errors;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Security;

namespace ProductsFlow.Inventory.Application.Stock.AdjustStock;

/// <summary>
/// Проверяет инициатора и атомарно сохраняет корректировку, аудит и сообщение outbox.
/// </summary>
public sealed class AdjustInventoryStockCommandHandler
{
    private readonly IInventoryUnitOfWorkFactory unitOfWorkFactory;

    /// <summary>
    /// Принимает фабрику изолированных транзакций Inventory.
    /// </summary>
    /// <param name="unitOfWorkFactory">Фабрика общей границы записи остатков и аудита.</param>
    public AdjustInventoryStockCommandHandler(IInventoryUnitOfWorkFactory unitOfWorkFactory)
    {
        this.unitOfWorkFactory = unitOfWorkFactory;
    }

    /// <summary>
    /// Изменяет остаток от имени администратора и фиксирует транзакцию только при успешной предметной операции.
    /// </summary>
    /// <param name="command">Команда с проверенной идентичностью и причиной изменения.</param>
    /// <param name="cancellationToken">Токен отмены открытия, записи и commit транзакции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит новый общий остаток либо именованную ошибку.</returns>
    public async Task<Result<InventoryView, DomainError>> HandleAsync(
        AdjustInventoryStockCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.Actor is null || command.Actor.Id == Guid.Empty || command.ProductId == Guid.Empty
            || string.IsNullOrWhiteSpace(command.Reason))
        {
            return Result.Failure<InventoryView, DomainError>(InventoryApplicationErrors.InvalidAdjustment());
        }

        if (command.Actor.Role != ActorRole.Admin)
        {
            return Result.Failure<InventoryView, DomainError>(ActorAuthorizationErrors.Forbidden());
        }

        await using var unitOfWork = await this.unitOfWorkFactory.BeginAsync(
            cancellationToken, actorId: command.Actor.Id.ToString("D"));

        var result = await unitOfWork.Inventory.AdjustAsync(
            command.ProductId, command.Delta, command.Reason, cancellationToken);

        if (result is null)
        {
            return Result.Failure<InventoryView, DomainError>(InventoryErrors.InventoryNotFound());
        }

        var adjustment = result.Value;

        if (adjustment.IsFailure)
        {
            return Result.Failure<InventoryView, DomainError>(adjustment.Error);
        }

        await unitOfWork.CommitAsync(cancellationToken);

        var inventory = adjustment.Value;
        var view = new InventoryView(inventory.ProductId, inventory.Quantity);

        return Result.Success<InventoryView, DomainError>(view);
    }
}
