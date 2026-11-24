using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: CatalogResult.
/// </summary>
public class CatalogResultTests
{
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-11-22T00:00:00Z");

    /// <summary>
    /// Проверяет объединение ошибок создания и неизменность товара при ошибке обновления.
    /// </summary>
    [Fact]
    public void CreateAggregatesValidationErrorsAndFailedUpdateDoesNotMutate()
    {
        var failed = Product.Create(Guid.NewGuid(), "x", "", -1m, "a", Guid.NewGuid(), BaseTime);
        Assert.True(failed.IsFailure);
        var errors = Assert.IsType<DomainErrorList>(failed.Error);
        Assert.Equal(new[] { "invalid_name", "invalid_category", "invalid_price" },
            errors.Errors.Select(error => error.Code));

        var product = Product.Create(Guid.NewGuid(), "Phone", "", 100m, "Phones", Guid.NewGuid(), BaseTime).Value;
        var failure = product.Update(BaseTime.AddMinutes(1), name: "x", price: -1m);
        Assert.True(failure.IsFailure);
        Assert.Equal("Phone", product.Name.Value);
        Assert.Equal(100m, product.Price.Value);
        Assert.Equal(1, product.SearchRevision.Value);
        Assert.Single(product.Events);
    }
}
