using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Views;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Команда оркестратора саги: применение результата складского резервирования к заказу и корзине.
/// </summary>
/// <param name="OrderId">Идентификатор заказа.</param>
/// <param name="ConfirmedProductIds">Идентификаторы товаров, подтверждённых складом.</param>
public sealed record ApplyReservationResultCommand(
    Guid OrderId,
    IReadOnlyCollection<Guid> ConfirmedProductIds) : ICommand<OrderView>;
