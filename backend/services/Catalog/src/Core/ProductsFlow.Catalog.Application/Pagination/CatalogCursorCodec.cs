using System.Buffers;
using System.Globalization;
using System.Text.Json;
using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Application.Pagination;

/// <summary>
/// Кодирует и декодирует курсоры витрины в совместимом с Python формате URL-safe Base64 от JSON-массива.
/// Использует SIMD <see cref="SearchValues{T}"/>, <c>stackalloc</c> и <see cref="Utf8JsonReader"/> / <see cref="Utf8JsonWriter"/>
/// для минимизации аллокаций в Gen 0.
/// </summary>
public sealed class CatalogCursorCodec : ICatalogCursorCodec
{
    private const int MaxTokenLength = 512;
    private const int MaxUtf8Length = 384;

    private static readonly SearchValues<char> AllowedCursorChars =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_+/=");

    private static ReadOnlySpan<byte> NewestUtf8 => "newest"u8;
    private static ReadOnlySpan<byte> PriceAscUtf8 => "price_asc"u8;
    private static ReadOnlySpan<byte> PriceDescUtf8 => "price_desc"u8;

    /// <inheritdoc />
    /// <exception cref="ArgumentException">Курсор не соответствует выбранной сортировке.</exception>
    public string Encode(CatalogListCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);

        if (!IsValid(cursor, cursor.Sort))
        {
            throw new ArgumentException("Invalid catalog cursor.", nameof(cursor));
        }

        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(SortUtf8(cursor.Sort));
            if (cursor.Sort == ProductListSortOption.Newest)
            {
                Span<char> timestampChars = stackalloc char[32];
                cursor.DateValue!.Value.UtcDateTime.TryFormat(
                    timestampChars,
                    out var tsWritten,
                    "yyyy-MM-dd'T'HH:mm:ss.ffffff",
                    CultureInfo.InvariantCulture);
                writer.WriteStringValue(timestampChars[..tsWritten]);
            }
            else
            {
                writer.WriteNumberValue(cursor.PriceValue!.Value);
            }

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
    public Result<CatalogListCursor, DomainError> Decode(string? token, ProductListSortOption expectedSort)
    {
        if (string.IsNullOrEmpty(token) || !Enum.IsDefined(expectedSort))
        {
            return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
        }

        var span = token.AsSpan();
        if (span.Length > MaxTokenLength || span.ContainsAnyExcept(AllowedCursorChars))
        {
            return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
        }

        var remainder = span.Length % 4;
        if (remainder == 1)
        {
            return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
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
            return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
        }

        try
        {
            var reader = new Utf8JsonReader(utf8[..bytesWritten]);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
            {
                return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
            }

            if (!reader.Read()
                || reader.TokenType != JsonTokenType.String
                || !reader.ValueTextEquals(SortUtf8(expectedSort)))
            {
                return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
            }

            DateTimeOffset? dateValue = null;
            decimal? priceValue = null;

            if (!reader.Read())
            {
                return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
            }

            if (expectedSort == ProductListSortOption.Newest)
            {
                if (reader.TokenType != JsonTokenType.String)
                {
                    return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
                }

                var rawDate = reader.GetString();
                if (rawDate is null
                    || !DateTimeOffset.TryParse(
                        rawDate,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal,
                        out var parsedDate))
                {
                    return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
                }

                dateValue = parsedDate;
            }
            else
            {
                if (reader.TokenType != JsonTokenType.Number || !reader.TryGetDecimal(out var parsedPrice))
                {
                    return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
                }

                priceValue = parsedPrice;
            }

            if (!reader.Read()
                || reader.TokenType != JsonTokenType.String
                || !reader.TryGetGuid(out var id))
            {
                return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.EndArray || reader.Read())
            {
                return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
            }

            var cursor = new CatalogListCursor(expectedSort, dateValue, priceValue, id);
            return IsValid(cursor, expectedSort)
                ? Result.Success<CatalogListCursor, DomainError>(cursor)
                : Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
        }
        catch (JsonException)
        {
            return Result.Failure<CatalogListCursor, DomainError>(CatalogCursorErrors.InvalidCursor());
        }
    }

    private static bool IsValid(CatalogListCursor cursor, ProductListSortOption sort)
    {
        return Enum.IsDefined(sort)
               && cursor.Sort == sort
               && (sort == ProductListSortOption.Newest
                   ? cursor.DateValue.HasValue && !cursor.PriceValue.HasValue
                   : cursor.PriceValue.HasValue && !cursor.DateValue.HasValue);
    }

    private static ReadOnlySpan<byte> SortUtf8(ProductListSortOption sort)
    {
        return sort switch
        {
            ProductListSortOption.Newest => NewestUtf8,
            ProductListSortOption.PriceAsc => PriceAscUtf8,
            ProductListSortOption.PriceDesc => PriceDescUtf8,
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
    }
}
