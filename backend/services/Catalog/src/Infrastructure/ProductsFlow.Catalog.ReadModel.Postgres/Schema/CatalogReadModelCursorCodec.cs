using System.Buffers;
using System.Globalization;
using System.Text.Json;
using ProductsFlow.Catalog.Application.ReadModels;

namespace ProductsFlow.Catalog.ReadModel.Postgres.Schema;

/// <summary>
/// Кодек keyset-курсоров для выделенной PostgreSQL Read-Model БД (<c>Newest</c>, <c>PriceAsc</c>, <c>PriceDesc</c>, <c>Popular</c>).
/// Использует SIMD <see cref="SearchValues{T}"/>, <c>stackalloc</c> и <see cref="Utf8JsonReader"/> / <see cref="Utf8JsonWriter"/>.
/// </summary>
public static class CatalogReadModelCursorCodec
{
    private const int MaxTokenLength = 512;
    private const int MaxUtf8Length = 384;

    private static readonly SearchValues<char> AllowedChars =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_+/=");

    private static ReadOnlySpan<byte> NewestUtf8 => "newest"u8;
    private static ReadOnlySpan<byte> PriceAscUtf8 => "price_asc"u8;
    private static ReadOnlySpan<byte> PriceDescUtf8 => "price_desc"u8;
    private static ReadOnlySpan<byte> PopularUtf8 => "popular"u8;

    /// <summary>
    /// Кодирует курсор последней карточки страницы в URL-safe Base64 токен.
    /// </summary>
    /// <param name="sort">Порядок сортировки витрины.</param>
    /// <param name="record">Последняя карточка текущей страницы.</param>
    /// <returns>Непрозрачный строковый курсор.</returns>
    public static string Encode(CatalogProductCardSortOption sort, CatalogProductCardRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(SortUtf8(sort));

            switch (sort)
            {
                case CatalogProductCardSortOption.Newest:
                    Span<char> tsChars = stackalloc char[32];
                    record.CreatedAtUtc.UtcDateTime.TryFormat(
                        tsChars,
                        out var tsWritten,
                        "yyyy-MM-dd'T'HH:mm:ss.ffffff",
                        CultureInfo.InvariantCulture);
                    writer.WriteStringValue(tsChars[..tsWritten]);
                    break;

                case CatalogProductCardSortOption.PriceAsc:
                case CatalogProductCardSortOption.PriceDesc:
                    writer.WriteNumberValue(record.Price);
                    break;

                case CatalogProductCardSortOption.Popular:
                    writer.WriteNumberValue(record.TotalSoldCount);
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(sort));
            }

            Span<char> guidChars = stackalloc char[36];
            record.ProductId.TryFormat(guidChars, out var guidWritten, "D");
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

    /// <summary>
    /// Декодирует курсор следующей страницы Read-Model БД, проверяя соответствие выбранной сортировке.
    /// </summary>
    /// <param name="token">Непрозрачный курсор из запроса клиента.</param>
    /// <param name="expectedSort">Ожидаемая сортировка.</param>
    /// <param name="cursor">Декодированное значение курсора при успехе.</param>
    /// <returns><c>true</c>, если курсор валиден и соответствует <paramref name="expectedSort"/>.</returns>
    public static bool TryDecode(
        string? token,
        CatalogProductCardSortOption expectedSort,
        out CatalogReadModelCursor cursor)
    {
        cursor = default;
        if (string.IsNullOrEmpty(token) || !Enum.IsDefined(expectedSort))
        {
            return false;
        }

        var span = token.AsSpan();
        if (span.Length > MaxTokenLength || span.ContainsAnyExcept(AllowedChars))
        {
            return false;
        }

        var remainder = span.Length % 4;
        if (remainder == 1)
        {
            return false;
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
        if (!Convert.TryFromBase64Chars(normalized, utf8, out var written) || written == 0)
        {
            return false;
        }

        try
        {
            var reader = new Utf8JsonReader(utf8[..written]);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
            {
                return false;
            }

            if (!reader.Read()
                || reader.TokenType != JsonTokenType.String
                || !reader.ValueTextEquals(SortUtf8(expectedSort)))
            {
                return false;
            }

            if (!reader.Read())
            {
                return false;
            }

            DateTimeOffset? createdAt = null;
            decimal? price = null;
            long? soldCount = null;

            switch (expectedSort)
            {
                case CatalogProductCardSortOption.Newest:
                    if (reader.TokenType != JsonTokenType.String)
                    {
                        return false;
                    }

                    var rawDate = reader.GetString();
                    if (rawDate is null
                        || !DateTimeOffset.TryParse(
                            rawDate,
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal,
                            out var parsedDate))
                    {
                        return false;
                    }

                    createdAt = parsedDate;
                    break;

                case CatalogProductCardSortOption.PriceAsc:
                case CatalogProductCardSortOption.PriceDesc:
                    if (reader.TokenType != JsonTokenType.Number || !reader.TryGetDecimal(out var parsedPrice))
                    {
                        return false;
                    }

                    price = parsedPrice;
                    break;

                case CatalogProductCardSortOption.Popular:
                    if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt64(out var parsedSold))
                    {
                        return false;
                    }

                    soldCount = parsedSold;
                    break;
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.String || !reader.TryGetGuid(out var productId))
            {
                return false;
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.EndArray || reader.Read())
            {
                return false;
            }

            cursor = new CatalogReadModelCursor(expectedSort, createdAt, price, soldCount, productId);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static ReadOnlySpan<byte> SortUtf8(CatalogProductCardSortOption sort)
    {
        return sort switch
        {
            CatalogProductCardSortOption.Newest => NewestUtf8,
            CatalogProductCardSortOption.PriceAsc => PriceAscUtf8,
            CatalogProductCardSortOption.PriceDesc => PriceDescUtf8,
            CatalogProductCardSortOption.Popular => PopularUtf8,
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
    }
}

/// <summary>
/// Значимое представление декодированного keyset-курсора PostgreSQL Read-Model БД.
/// </summary>
public readonly record struct CatalogReadModelCursor(
    CatalogProductCardSortOption Sort,
    DateTimeOffset? CreatedAtUtc,
    decimal? Price,
    long? TotalSoldCount,
    Guid ProductId);
