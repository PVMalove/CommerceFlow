using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Snapshots;

/// <summary>
/// Неизменяемый снимок строки корзины для сохранения и восстановления агрегата <see cref="Aggregates.Cart"/>.
/// </summary>
/// <param name="Id">Строго типизированный идентификатор строки корзины.</param>
/// <param name="ProductId">Строго типизированный идентификатор товара.</param>
/// <param name="Quantity">Положительное количество единиц товара.</param>
/// <param name="AddedAtUtc">Время добавления строки в корзину в UTC.</param>
/// <param name="LockedByOrderId">Заказ, закрепивший строку на время оформления, либо <c>null</c>.</param>
/// <param name="UnavailableReason">Причина недоступности товара либо <c>null</c>.</param>
public sealed record CartLineState(
    CartLineId Id,
    ProductId ProductId,
    LineQuantity Quantity,
    DateTimeOffset AddedAtUtc,
    OrderId? LockedByOrderId,
    string? UnavailableReason);
