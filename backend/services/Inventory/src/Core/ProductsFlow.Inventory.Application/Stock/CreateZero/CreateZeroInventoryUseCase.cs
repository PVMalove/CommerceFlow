using CSharpFunctionalExtensions;
using FluentValidation;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Inventory.Application.Stock.CreateZero;

/// <summary>
/// Идемпотентная команда создания начального нулевого складского остатка для нового товара.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
public sealed record CreateZeroInventoryCommand(Guid ProductId) : ICommand<InventoryView>;

/// <summary>
/// <c>Singleton</c>-валидатор команды <see cref="CreateZeroInventoryCommand"/>.
/// </summary>
public sealed class CreateZeroInventoryCommandValidator : AbstractValidator<CreateZeroInventoryCommand>
{
    /// <summary>
    /// Проверяет идентификатор товара через <see cref="ProductId.Create"/>.
    /// </summary>
    public CreateZeroInventoryCommandValidator()
    {
        RuleFor(x => x.ProductId).MustBeValueObject(ProductId.Create);
    }
}

/// <summary>
/// Обработчик идемпотентного создания нулевого остатка товара в PostgreSQL Write DB.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика транзакций Inventory.</param>
public sealed class CreateZeroInventoryCommandHandler(IInventoryUnitOfWorkFactory unitOfWorkFactory)
    : ICommandHandler<CreateZeroInventoryCommand, InventoryView>
{
    /// <inheritdoc />
    public async Task<Result<InventoryView, DomainError>> Handle(
        CreateZeroInventoryCommand command,
        CancellationToken cancellationToken)
    {
        await using var unitOfWork = await unitOfWorkFactory.BeginAsync(cancellationToken);
        _ = await unitOfWork.Inventory.CreateZeroAsync(command.ProductId, cancellationToken);
        var current = await unitOfWork.Inventory.GetByProductIdAsync(command.ProductId, cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);

        return Result.Success<InventoryView, DomainError>(
            new InventoryView(command.ProductId, current?.Quantity ?? 0));
    }
}
