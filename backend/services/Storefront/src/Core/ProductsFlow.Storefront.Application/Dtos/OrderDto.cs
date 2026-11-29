namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Публичное представление заказа покупателя.
/// </summary>
/// <param name="OrderId">UUID заказа.</param>
/// <param name="Status">Строковый статус заказа (<c>pending</c>, <c>completed</c>, <c>cancelled</c>, <c>expired</c>, <c>failed</c> или <c>unknown</c>).</param>
/// <param name="CreatedAt">Временная метка создания заказа в UTC (RFC 3339).</param>
/// <param name="Total">Итоговая сумма заказа.</param>
/// <param name="FailureCode">Код причины неудачи/отмены либо <c>null</c>.</param>
/// <param name="Lines">Товарные строки заказа.</param>
public sealed record OrderDto(
    string OrderId,
    string Status,
    string CreatedAt,
    MoneyDto Total,
    string? FailureCode,
    IReadOnlyList<OrderLineDto> Lines);
