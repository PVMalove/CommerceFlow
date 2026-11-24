namespace ProductsFlow.Order.Domain.Snapshots;

/// <summary>
/// Снимок строки корзины для восстановления без повторного выполнения операций.
/// </summary>
/// <param name="Id">Идентификатор записи.</param>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Quantity">Количество единиц товара.</param>
/// <param name="AddedAt">Время добавления строки в корзину.</param>
/// <param name="LockedByOrderId">Заказ, закрепивший строку; <c>null</c> означает свободную строку.</param>
/// <param name="UnavailableReason">Причина недоступности товара; <c>null</c>, если причина не установлена.</param>
public sealed record CartLineState(
    Guid Id,
    Guid ProductId,
    int Quantity,
    DateTimeOffset AddedAt,
    Guid? LockedByOrderId,
    string? UnavailableReason);
