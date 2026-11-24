namespace ProductsFlow.Catalog.Application.ReadModels;

/// <summary>
/// Обогащённая карточка товара для клиента, собранная за 1 запрос к выделенной PostgreSQL Read-Model БД
/// без единого синхронного HTTP-запроса к <c>Identity</c>, <c>Inventory</c> или <c>Order</c>.
/// </summary>
/// <param name="Id">Идентификатор товара.</param>
/// <param name="Name">Название товара.</param>
/// <param name="Description">Описание товара.</param>
/// <param name="Price">Точная цена товара в рублях.</param>
/// <param name="Category">Категория товара.</param>
/// <param name="OwnerId">Идентификатор владельца.</param>
/// <param name="OwnerRole">Роль владельца (из проекции <c>Identity</c>).</param>
/// <param name="IsActive">Признак активности карточки.</param>
/// <param name="AvailableStock">Доступный остаток на складе (из проекции <c>Inventory</c>).</param>
/// <param name="IsInStock">Флаг наличия на складе.</param>
/// <param name="TotalSoldCount">Суммарное число завершённых продаж (из проекции <c>Order</c>).</param>
/// <param name="IsBestseller">Признак хита продаж (рассчитывается по порогу <c>TotalSoldCount</c>).</param>
/// <param name="LastSoldAtUtc">Время последней продажи либо <c>null</c>.</param>
/// <param name="CreatedAtUtc">Время создания карточки в UTC.</param>
/// <param name="ImageUrl">Временный подписанный URL изображения либо <c>null</c>.</param>
public sealed record CatalogProductCardView(
    Guid Id,
    string Name,
    string Description,
    decimal Price,
    string Category,
    Guid OwnerId,
    string OwnerRole,
    bool IsActive,
    int AvailableStock,
    bool IsInStock,
    long TotalSoldCount,
    bool IsBestseller,
    DateTimeOffset? LastSoldAtUtc,
    DateTimeOffset CreatedAtUtc,
    string? ImageUrl = null)
{
    /// <summary>
    /// Порог продаж, начиная с которого карточка получает метку бестселлера.
    /// </summary>
    public const long BestsellerThreshold = 10;

    /// <summary>
    /// Создаёт клиентское представление из строки Read-Model БД и опциональной подписанной ссылки на изображение.
    /// </summary>
    /// <param name="record">Денормализованная строка из PostgreSQL Read-Model БД.</param>
    /// <param name="imageUrl">Свежий подписанный URL либо <c>null</c>.</param>
    /// <returns>Готовая обогащённая карточка товара.</returns>
    public static CatalogProductCardView FromRecord(CatalogProductCardRecord record, string? imageUrl = null)
    {
        ArgumentNullException.ThrowIfNull(record);

        return new CatalogProductCardView(
            record.ProductId,
            record.Name,
            record.Description,
            record.Price,
            record.Category,
            record.OwnerId,
            record.OwnerRole,
            record.Status == Domain.Enums.ProductStatus.Active,
            record.AvailableStock,
            record.IsInStock,
            record.TotalSoldCount,
            record.TotalSoldCount >= BestsellerThreshold,
            record.LastSoldAtUtc,
            record.CreatedAtUtc,
            imageUrl);
    }
}
