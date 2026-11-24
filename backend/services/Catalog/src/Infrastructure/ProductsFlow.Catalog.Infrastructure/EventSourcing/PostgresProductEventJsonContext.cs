using System.Text.Json.Serialization;

namespace ProductsFlow.Catalog.Infrastructure.EventSourcing;

/// <summary>
/// Source-generated JSON-контекст для событий Event Store переходного PostgreSQL-адаптера
/// (0 runtime-рефлексии и 0 пересозданий <see cref="System.Text.Json.JsonSerializerOptions"/> на запрос).
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    RespectRequiredConstructorParameters = true,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(ProductEventData))]
internal sealed partial class PostgresProductEventJsonContext : JsonSerializerContext;
