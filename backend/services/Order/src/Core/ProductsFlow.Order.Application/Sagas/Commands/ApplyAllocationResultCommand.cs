using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Views;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Команда оркестратора саги: подтверждение выделения товаров на складе (Pivot Transaction → <c>AwaitingCapture</c>).
/// </summary>
/// <param name="OrderId">Идентификатор заказа.</param>
public sealed record ApplyAllocationResultCommand(Guid OrderId) : ICommand<OrderView>;
