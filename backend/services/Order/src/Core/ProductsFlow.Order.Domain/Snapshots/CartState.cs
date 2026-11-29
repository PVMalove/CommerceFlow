using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Snapshots;

/// <summary>
/// Неизменяемый снимок state-based агрегата корзины для сохранения в PostgreSQL и восстановления.
/// </summary>
/// <param name="Id">Строго типизированный идентификатор корзины.</param>
/// <param name="UserId">Строго типизированный идентификатор покупателя.</param>
/// <param name="CreatedAtUtc">Временная метка создания корзины в UTC.</param>
/// <param name="Lines">Снимки товарных строк корзины.</param>
/// <param name="Version">Непрозрачный UUID версии состояния корзины (для BFF checkout).</param>
public sealed record CartState(
    CartId Id,
    CustomerId UserId,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<CartLineState> Lines,
    Guid? Version = null);
