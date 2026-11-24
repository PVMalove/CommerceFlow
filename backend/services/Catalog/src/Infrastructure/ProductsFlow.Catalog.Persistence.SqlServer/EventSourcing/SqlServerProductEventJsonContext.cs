using System.Text.Json.Serialization;

namespace ProductsFlow.Catalog.Persistence.SqlServer.EventSourcing;

/// <summary>
/// Версионированный JSON-конверт доменного события товара для Event Store MS SQL Server.
/// </summary>
/// <param name="SchemaVersion">Версия формата полезной нагрузки (текущая — 1).</param>
/// <param name="UserId">Идентификатор владельца товара.</param>
/// <param name="SearchRevision">Поисковая ревизия товара.</param>
/// <param name="State">Снимок состояния товара либо <c>null</c> для tombstone-события удаления.</param>
internal sealed record SqlServerProductEventData(
    int SchemaVersion,
    Guid UserId,
    int SearchRevision,
    SqlServerProductEventStateData? State);

/// <summary>
/// Сериализуемый снимок состояния товара внутри события Event Store с точной ценой <see cref="decimal"/>.
/// </summary>
/// <param name="Id">Идентификатор товара.</param>
/// <param name="Name">Название товара.</param>
/// <param name="Description">Описание товара.</param>
/// <param name="Price">Точная десятичная цена товара.</param>
/// <param name="Category">Категория товара.</param>
/// <param name="UserId">Идентификатор владельца.</param>
/// <param name="IsActive">Признак активности карточки.</param>
/// <param name="SearchRevision">Поисковая ревизия.</param>
/// <param name="CreatedAt">Время создания в UTC.</param>
internal sealed record SqlServerProductEventStateData(
    Guid Id,
    string Name,
    string Description,
    decimal Price,
    string Category,
    Guid UserId,
    bool IsActive,
    int SearchRevision,
    DateTimeOffset CreatedAt);

/// <summary>
/// Source-generated JSON-контекст для событий Event Store Catalog (0 рефлексии при replay и append).
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    RespectRequiredConstructorParameters = true,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(SqlServerProductEventData))]
internal sealed partial class SqlServerProductEventJsonContext : JsonSerializerContext;
