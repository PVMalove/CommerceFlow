namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Результат операции <c>POST /orders/checkout</c> с признаком идемпотентного повтора.
/// </summary>
/// <param name="Order">Созданный или повторно возвращённый заказ.</param>
/// <param name="Replayed"><c>true</c>, если заказ возвращён из ранее сохранённого ключа идемпотентности.</param>
public sealed record CheckoutResultDto(OrderDto Order, bool Replayed);
