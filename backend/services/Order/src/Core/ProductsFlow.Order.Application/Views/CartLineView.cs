namespace ProductsFlow.Order.Application.Views;

/// <summary>
/// Прикладное представление товарной строки серверной корзины.
/// </summary>
/// <param name="Id">Идентификатор строки корзины.</param>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Quantity">Количество единиц товара.</param>
/// <param name="AddedAtUtc">Время добавления строки в корзину в UTC.</param>
/// <param name="LockedByOrderId">Идентификатор заказа, закрепившего строку на время checkout, либо <c>null</c>.</param>
/// <param name="UnavailableReason">Причина недоступности товара либо <c>null</c>.</param>
public sealed record CartLineView(
    Guid Id,
    Guid ProductId,
    int Quantity,
    DateTimeOffset AddedAtUtc,
    Guid? LockedByOrderId,
    string? UnavailableReason);
