using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Application.Search;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Формирует канонический ключ кэша первой страницы поиска (<c>catalog:search:first-page:{sha256}</c>)
/// с нормализацией регистра/пробелов (<c>Trim</c> + <c>ToLowerInvariant</c>), версией представления и стековым <see cref="SHA256.HashData(ReadOnlySpan{byte}, Span{byte})"/>.
/// </summary>
public static class SearchCacheKeyBuilder
{
    /// <summary>
    /// Префикс всех ключей кэша первой страницы поиска в Redis.
    /// </summary>
    public const string KeyPrefix = "catalog:search:first-page:";

    /// <summary>
    /// Строит детерминированный ключ кэша для первой страницы поиска по критериям запроса (версия <c>v1</c>).
    /// </summary>
    /// <param name="criteria">Критерии поиска.</param>
    /// <returns>Ключ вида <c>catalog:search:first-page:&lt;64-hex-sha256&gt;</c>.</returns>
    public static string Build(ProductSearchCriteria criteria) => Build(criteria, "v1");

    /// <summary>
    /// Строит детерминированный ключ кэша для первой страницы поиска с учётом версии представления.
    /// </summary>
    /// <param name="criteria">Критерии поиска.</param>
    /// <param name="viewVersion">Версия представления кэша (например <c>v1</c>).</param>
    /// <returns>Ключ вида <c>catalog:search:first-page:[version:]&lt;64-hex-sha256&gt;</c>.</returns>
    public static string Build(ProductSearchCriteria criteria, string viewVersion)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        var normalizedVersion = string.IsNullOrWhiteSpace(viewVersion) ? "v1" : viewVersion.Trim();

        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            if (!string.Equals(normalizedVersion, "v1", StringComparison.Ordinal))
            {
                writer.WriteStringValue(normalizedVersion);
            }

            if (criteria.TenantId is { } tenantId)
            {
                writer.WriteStringValue(tenantId);
            }
            else
            {
                writer.WriteNullValue();
            }

            WriteNormalized(writer, criteria.Query);
            WriteNormalized(writer, criteria.Category);
            WriteNullableDecimal(writer, criteria.MinPrice);
            WriteNullableDecimal(writer, criteria.MaxPrice);
            writer.WriteStringValue(SortWireName(criteria.Sort));
            writer.WriteNumberValue(criteria.Limit);
            writer.WriteEndArray();
        }

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(buffer.WrittenSpan, hash);
        return string.Equals(normalizedVersion, "v1", StringComparison.Ordinal)
            ? string.Concat(KeyPrefix, Convert.ToHexStringLower(hash))
            : string.Concat(KeyPrefix, normalizedVersion, ":", Convert.ToHexStringLower(hash));
    }

    private static void WriteNormalized(Utf8JsonWriter writer, string? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStringValue(value.Trim().ToLowerInvariant());
    }

    private static void WriteNullableDecimal(Utf8JsonWriter writer, decimal? value)
    {
        if (value.HasValue)
        {
            writer.WriteNumberValue(value.Value);
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    private static ReadOnlySpan<byte> SortWireName(SearchSortOption sort)
    {
        return sort switch
        {
            SearchSortOption.Relevance => "relevance"u8,
            SearchSortOption.PriceAsc => "price_asc"u8,
            SearchSortOption.PriceDesc => "price_desc"u8,
            SearchSortOption.Newest => "newest"u8,
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
    }
}
