using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Catalog.Domain.Snapshots;

/// <summary>
/// Компактная значимая структура состояния товара для zero-alloc гибридного воспроизведения истории (replay).
/// Хранится inline внутри агрегата <c>Product</c> и передаётся в <c>Evolve</c> по readonly-ссылке (<c>in</c>).
/// </summary>
/// <param name="Id">Строго типизированный идентификатор товара.</param>
/// <param name="Name">Проверенное название товара.</param>
/// <param name="Description">Описание товара.</param>
/// <param name="Price">Точная неотрицательная цена товара в рублях.</param>
/// <param name="Category">Проверенная категория товара.</param>
/// <param name="OwnerId">Строго типизированный идентификатор владельца товара.</param>
/// <param name="Status">Жизненный статус товара в каталоге.</param>
/// <param name="SearchRevision">Монотонная ревизия для поисковой проекции.</param>
/// <param name="CreatedAtUtc">Время создания товара в UTC.</param>
public readonly record struct ProductStateData(
    ProductId Id,
    ProductName Name,
    string Description,
    ProductPrice Price,
    ProductCategory Category,
    OwnerId OwnerId,
    ProductStatus Status,
    SearchRevision SearchRevision,
    DateTimeOffset CreatedAtUtc)
{
    /// <summary>
    /// Признак активного состояния товара.
    /// </summary>
    public bool IsActive => Status == ProductStatus.Active;

    /// <summary>
    /// Признак терминально удалённого товара.
    /// </summary>
    public bool IsDeleted => Status == ProductStatus.Deleted;

    /// <summary>
    /// Материализует ссылочный снимок <see cref="ProductState"/> для внешнего потребителя или события.
    /// </summary>
    /// <returns>Неизменяемый экземпляр <see cref="ProductState"/>.</returns>
    public ProductState ToSnapshot()
    {
        return new ProductState(
            Id,
            Name,
            Description,
            Price,
            Category,
            OwnerId,
            Status,
            SearchRevision,
            CreatedAtUtc);
    }

    /// <summary>
    /// Преобразует ссылочный снимок <see cref="ProductState"/> в значимую структуру <see cref="ProductStateData"/>.
    /// </summary>
    /// <param name="snapshot">Снимок состояния товара.</param>
    /// <returns>Значимая копия полей состояния без аллокации в управляемой куче.</returns>
    public static ProductStateData FromSnapshot(ProductState snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return new ProductStateData(
            snapshot.Id,
            snapshot.Name,
            snapshot.Description,
            snapshot.Price,
            snapshot.Category,
            snapshot.OwnerId,
            snapshot.Status,
            snapshot.SearchRevision,
            snapshot.CreatedAtUtc);
    }
}
