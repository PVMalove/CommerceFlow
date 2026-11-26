using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Catalog.Domain.Snapshots;

/// <summary>
/// Неизменяемый снимок состояния товара для событий, проекций и чтения витрины без восстановления агрегата.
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
public sealed record ProductState(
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
    /// <summary>Tenant товара для проецирования.</summary>
    public Guid? TenantId
    {
        get;
        init;
    }

    /// <summary>
    /// Признак активного состояния товара на витрине.
    /// </summary>
    public bool IsActive => Status == ProductStatus.Active;

    /// <summary>
    /// Признак терминально удалённого товара.
    /// </summary>
    public bool IsDeleted => Status == ProductStatus.Deleted;
}
