using CSharpFunctionalExtensions;
using FluentValidation;
using ProductsFlow.Inventory.Application.Abstractions;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Inventory.Application.Projections;

/// <summary>
/// Команда идемпотентного обновления документной проекции остатка товара в MongoDB (<c>Host.ReadModelWorker</c>).
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Quantity">Общий остаток.</param>
/// <param name="Reserved">Зарезервированное количество.</param>
/// <param name="ProjectionVersion">Монотонная версия проекции.</param>
/// <param name="UpdatedAtUtc">Метка времени события в UTC.</param>
public sealed record ProjectInventoryStockCommand(
    Guid ProductId,
    int Quantity,
    int Reserved,
    long ProjectionVersion,
    DateTimeOffset UpdatedAtUtc) : ICommand;

/// <summary>
/// <c>Singleton</c>-валидатор команды <see cref="ProjectInventoryStockCommand"/>.
/// </summary>
public sealed class ProjectInventoryStockCommandValidator : AbstractValidator<ProjectInventoryStockCommand>
{
    /// <summary>
    /// Проверяет инварианты <c>ProductId</c>, <c>0 &lt;= Reserved &lt;= Quantity</c> и неотрицательную версию проекции.
    /// </summary>
    public ProjectInventoryStockCommandValidator()
    {
        RuleFor(x => x.ProductId).MustBeValueObject(ProductId.Create);
        RuleFor(x => x.Quantity).MustBeValueObject(StockQuantity.Create);
        RuleFor(x => x.Reserved).MustBeValueObject(StockQuantity.Create);
        RuleFor(x => x)
            .Must(x => x.Reserved <= x.Quantity)
            .WithDomainError(DomainError.Validation("invalid_stock_projection",
                "Зарезервированное количество не может превышать общий остаток"));
        RuleFor(x => x.ProjectionVersion)
            .GreaterThanOrEqualTo(0)
            .WithDomainError(DomainError.Validation("invalid_projection_version",
                "Версия проекции не может быть отрицательной", "projection_version"));
    }
}

/// <summary>
/// Обработчик проекции остатка товара в <see cref="IInventoryReadModelProjector"/>.
/// </summary>
/// <param name="projector">Узкий ISP-проектор MongoDB Read-Model БД.</param>
public sealed class ProjectInventoryStockCommandHandler(IInventoryReadModelProjector projector)
    : ICommandHandler<ProjectInventoryStockCommand>
{
    /// <inheritdoc />
    public async Task<UnitResult<DomainError>> Handle(
        ProjectInventoryStockCommand command,
        CancellationToken cancellationToken)
    {
        var view = new InventoryStockReadView(
            command.ProductId,
            command.Quantity,
            command.Reserved,
            command.Quantity - command.Reserved,
            command.ProjectionVersion,
            command.UpdatedAtUtc);

        await projector.UpsertStockAsync(view, cancellationToken);
        return UnitResult.Success<DomainError>();
    }
}

/// <summary>
/// Команда идемпотентного обновления документной карточки резерва заказа в MongoDB (<c>Host.ReadModelWorker</c>).
/// </summary>
/// <param name="OrderId">Идентификатор заказа.</param>
/// <param name="Status">Статус резерва.</param>
/// <param name="ExpiresAtUtc">Срок действия резерва в UTC.</param>
/// <param name="Lines">Встроенные позиции резерва.</param>
/// <param name="ProjectionVersion">Монотонная версия проекции.</param>
/// <param name="UpdatedAtUtc">Метка времени события в UTC.</param>
public sealed record ProjectInventoryReservationCommand(
    Guid OrderId,
    string Status,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlyList<InventoryReservationLineReadView> Lines,
    long ProjectionVersion,
    DateTimeOffset UpdatedAtUtc) : ICommand;

/// <summary>
/// <c>Singleton</c>-валидатор команды <see cref="ProjectInventoryReservationCommand"/>.
/// </summary>
public sealed class ProjectInventoryReservationCommandValidator : AbstractValidator<ProjectInventoryReservationCommand>
{
    /// <summary>
    /// Проверяет идентификатор заказа, статус, список строк и версию проекции.
    /// </summary>
    public ProjectInventoryReservationCommandValidator()
    {
        RuleFor(x => x.OrderId).MustBeValueObject(OrderId.Create);
        RuleFor(x => x.Status)
            .NotEmpty()
            .WithDomainError(DomainError.Validation("invalid_reservation_status", "Статус резерва обязателен", "status"));
        RuleFor(x => x.Lines)
            .NotNull()
            .WithDomainError(DomainError.Validation("invalid_reservation_lines", "Список строк резерва обязателен", "lines"));
        RuleFor(x => x.ProjectionVersion)
            .GreaterThanOrEqualTo(0)
            .WithDomainError(DomainError.Validation("invalid_projection_version",
                "Версия проекции не может быть отрицательной", "projection_version"));
    }
}

/// <summary>
/// Обработчик проекции карточки резерва заказа в <see cref="IInventoryReadModelProjector"/>.
/// </summary>
/// <param name="projector">Узкий ISP-проектор MongoDB Read-Model БД.</param>
public sealed class ProjectInventoryReservationCommandHandler(IInventoryReadModelProjector projector)
    : ICommandHandler<ProjectInventoryReservationCommand>
{
    /// <inheritdoc />
    public async Task<UnitResult<DomainError>> Handle(
        ProjectInventoryReservationCommand command,
        CancellationToken cancellationToken)
    {
        var view = new InventoryReservationReadView(
            command.OrderId,
            command.Status,
            command.ExpiresAtUtc,
            command.Lines,
            command.ProjectionVersion,
            command.UpdatedAtUtc);

        await projector.UpsertReservationAsync(view, cancellationToken);
        return UnitResult.Success<DomainError>();
    }
}
