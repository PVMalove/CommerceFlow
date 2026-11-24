using System.Buffers;
using System.Text.Json;
using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Application.Pagination;

/// <summary>
/// Zero-alloc декодер и кодер курсоров поиска OpenSearch (<c>search_after</c>) на базе
/// <see cref="SearchValues{T}"/>, <c>stackalloc</c> и <see cref="Utf8JsonReader"/> / <see cref="Utf8JsonWriter"/>.
/// </summary>
public sealed class SearchCursorCodec : ISearchCursorCodec
{
    private const int MaxTokenLength = 512;
    private const int MaxUtf8Length = 384;

    private static readonly SearchValues<char> AllowedCursorChars =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_+/=");

    private static ReadOnlySpan<byte> RelevanceUtf8 => "relevance"u8;
    private static ReadOnlySpan<byte> PriceAscUtf8 => "price_asc"u8;
    private static ReadOnlySpan<byte> PriceDescUtf8 => "price_desc"u8;
    private static ReadOnlySpan<byte> NewestUtf8 => "newest"u8;

    /// <summary>
    /// Выбирает порядок сортировки поиска по умолчанию: <see cref="SearchSortOption.Relevance"/> при непустом тексте,
    /// иначе <see cref="SearchSortOption.Newest"/> (1 в 1 с Python <c>resolve_search_sort</c>).
    /// </summary>
    /// <param name="query">Поисковая строка либо <c>null</c>.</param>
    /// <param name="requestedSort">Явно запрошенная сортировка либо <c>null</c>.</param>
    /// <returns>Итоговый порядок сортировки поиска.</returns>
    public static SearchSortOption ResolveSort(string? query, SearchSortOption? requestedSort)
    {
        if (requestedSort.HasValue)
        {
            return requestedSort.Value;
        }

        return string.IsNullOrWhiteSpace(query)
            ? SearchSortOption.Newest
            : SearchSortOption.Relevance;
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">Сортировка не определена или <c>SortValue</c> не является конечным числом.</exception>
    public string Encode(SearchCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);

        if (!Enum.IsDefined(cursor.Sort) || !double.IsFinite(cursor.SortValue))
        {
            throw new ArgumentException("Invalid search cursor.", nameof(cursor));
        }

        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(SortUtf8(cursor.Sort));
            writer.WriteNumberValue(cursor.SortValue);
            Span<char> guidChars = stackalloc char[36];
            cursor.ProductId.TryFormat(guidChars, out var guidWritten, "D");
            writer.WriteStringValue(guidChars[..guidWritten]);
            writer.WriteEndArray();
        }

        var utf8 = buffer.WrittenSpan;
        var base64Length = ((utf8.Length + 2) / 3) * 4;
        Span<char> chars = base64Length <= MaxTokenLength
            ? stackalloc char[base64Length]
            : new char[base64Length];

        Convert.TryToBase64Chars(utf8, chars, out var charsWritten);
        for (var index = 0; index < charsWritten; index++)
        {
            if (chars[index] == '+')
            {
                chars[index] = '-';
            }
            else if (chars[index] == '/')
            {
                chars[index] = '_';
            }
        }

        return new string(chars[..charsWritten]);
    }

    /// <inheritdoc />
    public Result<SearchCursor, DomainError> Decode(string? token, SearchSortOption expectedSort)
    {
        if (string.IsNullOrEmpty(token) || !Enum.IsDefined(expectedSort))
        {
            return Result.Failure<SearchCursor, DomainError>(CatalogApplicationErrors.InvalidSearchCursor());
        }

        var span = token.AsSpan();
        if (span.Length > MaxTokenLength || span.ContainsAnyExcept(AllowedCursorChars))
        {
            return Result.Failure<SearchCursor, DomainError>(CatalogApplicationErrors.InvalidSearchCursor());
        }

        var remainder = span.Length % 4;
        if (remainder == 1)
        {
            return Result.Failure<SearchCursor, DomainError>(CatalogApplicationErrors.InvalidSearchCursor());
        }

        var paddedLength = remainder == 0 ? span.Length : span.Length + (4 - remainder);
        Span<char> normalized = stackalloc char[paddedLength];
        for (var index = 0; index < span.Length; index++)
        {
            normalized[index] = span[index] switch
            {
                '-' => '+',
                '_' => '/',
                var ch => ch
            };
        }

        for (var index = span.Length; index < paddedLength; index++)
        {
            normalized[index] = '=';
        }

        Span<byte> utf8 = stackalloc byte[MaxUtf8Length];
        if (!Convert.TryFromBase64Chars(normalized, utf8, out var bytesWritten) || bytesWritten == 0)
        {
            return Result.Failure<SearchCursor, DomainError>(CatalogApplicationErrors.InvalidSearchCursor());
        }

        try
        {
            var reader = new Utf8JsonReader(utf8[..bytesWritten]);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
            {
                return Result.Failure<SearchCursor, DomainError>(CatalogApplicationErrors.InvalidSearchCursor());
            }

            if (!reader.Read()
                || reader.TokenType != JsonTokenType.String
                || !reader.ValueTextEquals(SortUtf8(expectedSort)))
            {
                return Result.Failure<SearchCursor, DomainError>(CatalogApplicationErrors.InvalidSearchCursor());
            }

            if (!reader.Read()
                || reader.TokenType != JsonTokenType.Number
                || !reader.TryGetDouble(out var sortValue)
                || !double.IsFinite(sortValue))
            {
                return Result.Failure<SearchCursor, DomainError>(CatalogApplicationErrors.InvalidSearchCursor());
            }

            if (!reader.Read()
                || reader.TokenType != JsonTokenType.String
                || !reader.TryGetGuid(out var productId))
            {
                return Result.Failure<SearchCursor, DomainError>(CatalogApplicationErrors.InvalidSearchCursor());
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.EndArray || reader.Read())
            {
                return Result.Failure<SearchCursor, DomainError>(CatalogApplicationErrors.InvalidSearchCursor());
            }

            return Result.Success<SearchCursor, DomainError>(new SearchCursor(expectedSort, sortValue, productId));
        }
        catch (JsonException)
        {
            return Result.Failure<SearchCursor, DomainError>(CatalogApplicationErrors.InvalidSearchCursor());
        }
    }

    private static ReadOnlySpan<byte> SortUtf8(SearchSortOption sort)
    {
        return sort switch
        {
            SearchSortOption.Relevance => RelevanceUtf8,
            SearchSortOption.PriceAsc => PriceAscUtf8,
            SearchSortOption.PriceDesc => PriceDescUtf8,
            SearchSortOption.Newest => NewestUtf8,
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
    }
}
