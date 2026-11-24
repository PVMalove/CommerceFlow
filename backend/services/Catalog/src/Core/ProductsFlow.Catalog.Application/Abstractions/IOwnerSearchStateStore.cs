using ProductsFlow.Catalog.Application.Search;

namespace ProductsFlow.Catalog.Application.Abstractions;

/// <summary>
/// Хранилище локального состояния активности владельца в поисковом воркере (deny-by-default без HTTP-вызовов к Identity).
/// </summary>
public interface IOwnerSearchStateStore
{
    /// <summary>
    /// Возвращает сохранённое состояние владельца либо <c>null</c>, если события владельца ещё не наблюдались.
    /// </summary>
    /// <param name="userId">Идентификатор владельца.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Состояние владельца либо <c>null</c>.</returns>
    Task<OwnerSearchState?> GetAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Применяет обновление состояния владельца при условии, что <c>LastAppliedOutboxId</c> новее сохранённого.
    /// </summary>
    /// <param name="state">Новое состояние владельца из события Identity.</param>
    /// <param name="cancellationToken">Токен отмены записи.</param>
    /// <returns><c>true</c>, если состояние обновлено; <c>false</c> для дубликата или устаревшего события.</returns>
    Task<bool> UpsertAsync(OwnerSearchState state, CancellationToken cancellationToken = default);
}
