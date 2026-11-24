namespace ProductsFlow.Catalog.Application.Search;

/// <summary>
/// Локальный флаг активности владельца в поисковом воркере (deny-by-default при отсутствии записи).
/// </summary>
/// <param name="UserId">Идентификатор владельца.</param>
/// <param name="IsActive">Признак активности владельца.</param>
/// <param name="LastAppliedOutboxId">Последний применённый номер outbox Identity.</param>
public sealed record OwnerSearchState(
    Guid UserId,
    bool IsActive,
    long LastAppliedOutboxId);
