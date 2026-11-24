namespace ProductsFlow.Catalog.Application.Search;

/// <summary>
/// Самодостаточный снимок товара для индексации в OpenSearch.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="UserId">Идентификатор владельца.</param>
/// <param name="Name">Название товара.</param>
/// <param name="Description">Описание товара.</param>
/// <param name="Category">Категория товара.</param>
/// <param name="Price">Точная цена товара в рублях.</param>
/// <param name="IsActive">Признак активности товара.</param>
/// <param name="SearchRevision">Поисковая ревизия для external versioning OpenSearch.</param>
/// <param name="CreatedAtUtc">Время создания товара в UTC.</param>
public sealed record ProductSearchSnapshot(
    Guid ProductId,
    Guid UserId,
    string Name,
    string Description,
    string Category,
    decimal Price,
    bool IsActive,
    int SearchRevision,
    DateTimeOffset CreatedAtUtc);
