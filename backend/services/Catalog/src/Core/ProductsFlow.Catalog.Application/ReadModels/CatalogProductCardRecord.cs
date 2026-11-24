using ProductsFlow.Catalog.Domain.Enums;

namespace ProductsFlow.Catalog.Application.ReadModels;

/// <summary>
/// Денормализованная строка материализованной вьюшки <c>catalog_product_cards</c> в выделенной CQRS Read-Model БД (PostgreSQL).
/// Объединяет данные из 4 микросервисов (<c>Catalog</c> + <c>Identity</c> + <c>Inventory</c> + <c>Order</c>) с независимыми
/// версиями (watermarks) по каждому источнику для защиты от out-of-order доставки событий.
/// </summary>
/// <param name="ProductId">Идентификатор товара (<c>Catalog</c>).</param>
/// <param name="Name">Название товара (<c>Catalog</c>).</param>
/// <param name="Description">Описание товара (<c>Catalog</c>).</param>
/// <param name="Price">Точная цена товара в рублях (<c>Catalog</c>).</param>
/// <param name="Category">Категория товара (<c>Catalog</c>).</param>
/// <param name="Status">Жизненный статус товара (<c>Catalog</c>).</param>
/// <param name="CreatedAtUtc">Время создания товара в UTC (<c>Catalog</c>).</param>
/// <param name="ImageS3Key">Ключ изображения в S3/MinIO либо <c>null</c> (<c>Catalog</c>).</param>
/// <param name="ImageUpdatedAtUtc">Время обновления изображения либо <c>null</c> (<c>Catalog</c>).</param>
/// <param name="OwnerId">Идентификатор продавца (<c>Catalog</c> / <c>Identity</c>).</param>
/// <param name="OwnerRole">Роль продавца (<c>Identity</c>).</param>
/// <param name="OwnerIsActive">Признак активности продавца (<c>Identity</c>).</param>
/// <param name="AvailableStock">Доступный к заказу остаток на складе (<c>Inventory</c>).</param>
/// <param name="ReservedStock">Зарезервированный остаток под активные заказы (<c>Inventory</c>).</param>
/// <param name="TotalSoldCount">Суммарное число проданных единиц (<c>Order</c>).</param>
/// <param name="LastSoldAtUtc">Время последней завершённой продажи либо <c>null</c> (<c>Order</c>).</param>
/// <param name="CatalogSearchRevision">Последняя применённая ревизия из <c>Catalog</c>.</param>
/// <param name="OwnerProjectionVersion">Последний применённый outbox ID из <c>Identity</c>.</param>
/// <param name="InventoryProjectionVersion">Последняя применённая версия из <c>Inventory</c>.</param>
/// <param name="OrderProjectionVersion">Последняя применённая версия из <c>Order</c>.</param>
public sealed record CatalogProductCardRecord(
    Guid ProductId,
    string Name,
    string Description,
    decimal Price,
    string Category,
    ProductStatus Status,
    DateTimeOffset CreatedAtUtc,
    string? ImageS3Key,
    DateTimeOffset? ImageUpdatedAtUtc,
    Guid OwnerId,
    string OwnerRole,
    bool OwnerIsActive,
    int AvailableStock,
    int ReservedStock,
    long TotalSoldCount,
    DateTimeOffset? LastSoldAtUtc,
    int CatalogSearchRevision,
    long OwnerProjectionVersion,
    long InventoryProjectionVersion,
    long OrderProjectionVersion)
{
    /// <summary>
    /// Признак наличия товара на складе (<c>AvailableStock &gt; 0</c>).
    /// </summary>
    public bool IsInStock => AvailableStock > 0;
}
