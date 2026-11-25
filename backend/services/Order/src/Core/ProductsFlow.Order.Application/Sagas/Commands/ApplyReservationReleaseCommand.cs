using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.Enums;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Команда оркестратора саги: обработка освобождения или истечения складского резерва с координацией возврата строк в корзину.
/// </summary>
/// <param name="OrderId">Идентификатор заказа.</param>
/// <param name="Reason">Причина освобождения складского резерва.</param>
public sealed record ApplyReservationReleaseCommand(Guid OrderId, ReleaseReason Reason) : ICommand<OrderView>;
