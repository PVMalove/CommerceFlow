using ProductsFlow.Order.Application.Views;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Результат выполнения команды оформления заказа с признаком идемпотентного повтора.
/// </summary>
/// <param name="Order">Представление созданного или ранее зафиксированного заказа.</param>
/// <param name="Replayed"><c>true</c>, если заказ возвращён из ранее сохранённого ключа идемпотентности.</param>
public sealed record CheckoutExecutionResult(OrderView Order, bool Replayed);
