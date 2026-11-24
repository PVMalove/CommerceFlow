namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Строка таблицы витрины <c>products</c> для тестового контекста проверки импорта и восстановления.
/// </summary>
/// <param name="Id">Идентификатор товара.</param>
/// <param name="Name">Название товара.</param>
/// <param name="Description">Описание товара.</param>
/// <param name="Price">Цена товара.</param>
/// <param name="Category">Категория товара.</param>
/// <param name="UserId">Идентификатор владельца.</param>
/// <param name="IsActive">Признак активности.</param>
/// <param name="SearchRevision">Поисковая ревизия.</param>
/// <param name="CreatedAt">Время создания товара в UTC.</param>
internal sealed record CatalogProductProbeRow(
    Guid Id,
    string Name,
    string Description,
    double Price,
    string Category,
    Guid UserId,
    bool IsActive,
    int SearchRevision,
    DateTimeOffset CreatedAt);
