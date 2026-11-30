using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using ProductsFlow.Catalog.Application.ReadModels;

namespace ProductsFlow.Catalog.ReadModel.Postgres.Caching;

/// <summary>
/// Формирует канонические ключи кэша для публичной карточки и первой страницы списка PostgreSQL Read-Model
/// (<c>tenant</c>, <c>viewVersion</c> и нормализованные параметры, влияющие на ответ).
/// </summary>
public static class ReadModelCacheKeyBuilder
{
    /// <summary>Префикс ключей публичных карточек товаров в Redis.</summary>
    public const string CardPrefix = "catalog:readmodel:card:";

    /// <summary>Префикс ключей первой страницы списка товаров в Redis.</summary>
    public const string ListPrefix = "catalog:readmodel:list:";

    /// <summary>
    /// Строит детерминированный ключ кэша для публичной карточки товара.
    /// </summary>
    /// <param name="tenantId">Идентификатор tenant (или <c>null</c> для legacy).</param>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="viewVersion">Версия представления.</param>
    /// <returns>Канонический ключ кэша карточки.</returns>
    public static string BuildCardKey(Guid? tenantId, Guid productId, string viewVersion = "v1")
    {
        var version = string.IsNullOrWhiteSpace(viewVersion) ? "v1" : viewVersion.Trim();
        var tenantSegment = tenantId.HasValue ? tenantId.Value.ToString("N") : "legacy";
        return $"{CardPrefix}{version}:{tenantSegment}:{productId:N}";
    }

    /// <summary>
    /// Строит детерминированный SHA-256 ключ для первой страницы списка карточек.
    /// </summary>
    /// <param name="criteria">Критерии фильтрации, сортировки и размера страницы.</param>
    /// <param name="viewVersion">Версия представления.</param>
    /// <returns>Канонический ключ кэша первой страницы списка.</returns>
    public static string BuildFirstPageListKey(ProductCardListCriteria criteria, string viewVersion = "v1")
    {
        ArgumentNullException.ThrowIfNull(criteria);
        var version = string.IsNullOrWhiteSpace(viewVersion) ? "v1" : viewVersion.Trim();

        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(version);
            if (criteria.TenantId is { } tenantId)
            {
                writer.WriteStringValue(tenantId);
            }
            else
            {
                writer.WriteNullValue();
            }

            if (criteria.Category is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                writer.WriteStringValue(criteria.Category.Trim().ToLowerInvariant());
            }

            if (criteria.MinPrice.HasValue)
            {
                writer.WriteNumberValue(criteria.MinPrice.Value);
            }
            else
            {
                writer.WriteNullValue();
            }

            if (criteria.MaxPrice.HasValue)
            {
                writer.WriteNumberValue(criteria.MaxPrice.Value);
            }
            else
            {
                writer.WriteNullValue();
            }

            writer.WriteBooleanValue(criteria.OnlyInStock);
            writer.WriteStringValue(criteria.Sort.ToString());
            writer.WriteNumberValue(criteria.Limit);
            writer.WriteEndArray();
        }

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(buffer.WrittenSpan, hash);
        return string.Concat(ListPrefix, version, ":", Convert.ToHexStringLower(hash));
    }
}
