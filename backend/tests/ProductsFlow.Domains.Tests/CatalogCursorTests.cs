using System.Text;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Domain.Specifications;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Совместимость курсоров каталога с форматом Python и проверка повреждённых входных данных.
/// </summary>
public class CatalogCursorTests : IDisposable
{
    private readonly ServiceProvider services = new ServiceCollection()
        .AddSingleton<ICatalogCursorCodec, CatalogCursorCodec>().BuildServiceProvider();

    private ICatalogCursorCodec CursorCodec => this.services.GetRequiredService<ICatalogCursorCodec>();

    /// <summary>
    /// Проверяет чтение Python-курсоров и сохранение сортировки, UUID и точной десятичной цены при повторном кодировании.
    /// </summary>
    [Fact]
    public void ReadsPythonCursorsAndRoundTripsValues()
    {
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var token = Token("[\"newest\", \"2026-08-30T12:00:00.123456\", \"11111111-1111-1111-1111-111111111111\"]");
        var cursor = CursorCodec.Decode(token, ProductListSortOption.Newest).Value;
        Assert.Equal(id, cursor.ProductId);
        Assert.Equal(DateTimeOffset.Parse("2026-08-30T12:00:00.123456Z"), cursor.DateValue);
        Assert.Equal(cursor, CursorCodec.Decode(CursorCodec.Encode(cursor), cursor.Sort).Value);

        var price = new CatalogListCursor(ProductListSortOption.PriceAsc, null, 12.5m, id);
        Assert.Equal(price, CursorCodec.Decode(CursorCodec.Encode(price), price.Sort).Value);
    }

    /// <summary>
    /// Проверяет отказ для повреждённого Base64, неверной формы JSON, типа цены и другой сортировки.
    /// </summary>
    [Fact]
    public void RejectsMalformedOrMismatchedCursors()
    {
        string?[] invalid =
        [
            null, "", "%%%", "eyA=\n", Token("null"), Token("{}"), Token("[]"),
            Token("[\"price_asc\",true,\"11111111-1111-1111-1111-111111111111\"]"),
            Token("[\"price_asc\",\"12\",\"11111111-1111-1111-1111-111111111111\"]"),
            Token("[\"price_asc\",12,\"invalid\"]"),
            Token("[\"newest\",\"yesterday\",\"11111111-1111-1111-1111-111111111111\"]")
        ];
        foreach (var token in invalid)
        {
            Assert.Equal("invalid_cursor", CursorCodec.Decode(token, ProductListSortOption.PriceAsc).Error.Code);
        }

        var encoded = CursorCodec.Encode(new(ProductListSortOption.PriceDesc, null, 1m, Guid.NewGuid()));
        Assert.True(CursorCodec.Decode(encoded, ProductListSortOption.PriceAsc).IsFailure);
        Assert.Throws<ArgumentException>(() =>
            CursorCodec.Encode(new(ProductListSortOption.PriceAsc, DateTimeOffset.UtcNow, null, Guid.NewGuid())));
    }

    /// <summary>
    /// Освобождает контейнер зависимостей теста.
    /// </summary>
    public void Dispose()
    {
        this.services.Dispose();
    }

    private static string Token(string json)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).Replace('+', '-').Replace('/', '_');
    }
}
