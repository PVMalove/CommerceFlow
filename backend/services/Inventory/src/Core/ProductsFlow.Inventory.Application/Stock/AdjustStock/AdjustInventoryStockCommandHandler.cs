using CSharpFunctionalExtensions;
using FluentValidation;
using ProductsFlow.Inventory.Application.Errors;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Inventory.Application.Stock.AdjustStock;

/// <summary>
/// <c>Singleton</c>-валидатор команды <see cref="AdjustInventoryStockCommand"/>, делегирующий инварианты
/// фабрикам <see cref="ProductId.Create"/> и <see cref="AdjustmentReason.Create"/>.
/// </summary>
public sealed class AdjustInventoryStockCommandValidator : AbstractValidator<AdjustInventoryStockCommand>
{
    /// <summary>
    /// Настраивает правила проверки инициатора, товара и причины корректировки.
    /// </summary>
    public AdjustInventoryStockCommandValidator()
    {
        RuleFor(x => x.Actor)
            .Must(actor => actor is not null && actor.Id != Guid.Empty)
            .WithDomainError(InventoryApplicationErrors.InvalidAdjustment());

        RuleFor(x => x.ProductId)
            .MustBeValueObject(ProductId.Create);

        RuleFor(x => x.Reason)
            .MustBeValueObject(AdjustmentReason.Create);
    }
}

/// <summary>
/// Проверяет инициатора и атомарно сохраняет корректировку, аудит и сообщение outbox.
/// </summary>
public sealed class AdjustInventoryStockCommandHandler
    : ICommandHandler<AdjustInventoryStockCommand, InventoryView>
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

    /// <inheritdoc />
    public Task<Result<InventoryView, DomainError>> Handle(
        AdjustInventoryStockCommand command,
        CancellationToken cancellationToken) =>
        HandleAsync(command, cancellationToken);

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

        var normalizedReason = AdjustmentReason.Create(command.Reason);
        if (normalizedReason.IsFailure)
        {
            return Result.Failure<InventoryView, DomainError>(normalizedReason.Error);
        }

        await using var unitOfWork = await this.unitOfWorkFactory.BeginAsync(
            cancellationToken, actorId: command.Actor.Id.ToString("D"));

        var result = await unitOfWork.Inventory.AdjustAsync(
            command.ProductId, command.Delta, normalizedReason.Value.Value, cancellationToken);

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
