namespace ProductsFlow.Catalog.Infrastructure.EventSourcing;

/// <summary>
/// Внутренний JSON-снимок состояния товара для версионированной схемы хранения событий (версия 1).
/// Изолирует формат сериализации event store от доменных объектов-значений.
/// </summary>
/// <param name="Id">Идентификатор товара.</param>
/// <param name="Name">Название товара.</param>
/// <param name="Description">Описание товара.</param>
/// <param name="Price">Цена товара в рублях.</param>
/// <param name="Category">Категория товара.</param>
/// <param name="UserId">Идентификатор владельца товара.</param>
/// <param name="IsActive">Признак активности товара.</param>
/// <param name="SearchRevision">Поисковая ревизия товара.</param>
/// <param name="CreatedAt">Время создания товара в UTC.</param>
internal sealed record ProductEventStateData(
    Guid Id,
    string Name,
    string Description,
    decimal Price,
    string Category,
    Guid UserId,
    bool IsActive,
    int SearchRevision,
    DateTimeOffset CreatedAt);
