namespace ProductsFlow.Order.Domain.Snapshots;

/// <summary>
/// Снимок корзины для восстановления без повторного выполнения операций.
/// </summary>
/// <param name="Id">Идентификатор записи.</param>
/// <param name="UserId">Идентификатор пользователя.</param>
/// <param name="CreatedAt">Время создания записи с часовым поясом.</param>
/// <param name="Lines">Строки агрегата, доступные только для чтения.</param>
public sealed record CartState(Guid Id, Guid UserId, DateTimeOffset CreatedAt, IReadOnlyList<CartLineState> Lines);
