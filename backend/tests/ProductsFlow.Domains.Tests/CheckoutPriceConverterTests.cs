using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Products;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверяет денежный контракт Python и отсутствие токена в строковых представлениях команд.
/// </summary>
public sealed class CheckoutPriceConverterTests : IDisposable
{
    private readonly ServiceProvider services = new ServiceCollection().AddCatalogApplication().BuildServiceProvider();

    /// <summary>
    /// Проверяет округление через десятичное представление, включая половину копейки и экспоненциальную запись.
    /// </summary>
    /// <param name="rubles">Цена в рублях.</param>
    /// <param name="expected">Ожидаемая цена в целых копейках.</param>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.005, 1)]
    [InlineData(1.005, 101)]
    [InlineData(1.015, 102)]
    [InlineData(2.675, 268)]
    [InlineData(10.994, 1099)]
    [InlineData(1e-20, 0)]
    [InlineData(1234567.89, 123456789)]
    public void MatchesPythonDecimalHalfUp(double rubles, long expected)
    {
        Assert.Equal(expected, this.services.GetRequiredService<CheckoutPriceConverter>().ToKopecks(rubles).Value);
    }

    /// <summary>
    /// Проверяет возврат структурированной ошибки для непредставимой или недопустимой цены.
    /// </summary>
    [Fact]
    public void RejectsInvalidAndOverflowingPrices()
    {
        var converter = this.services.GetRequiredService<CheckoutPriceConverter>();
        foreach (var price in new[]
                     { -0.01, double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.MaxValue, 1e20 })
        {
            Assert.Equal("INVALID_CHECKOUT_PRICE", converter.ToKopecks(price).Error.Code);
        }
    }

    /// <summary>
    /// Проверяет, что вывод вызывающего и содержащей его команды не раскрывает bearer-токен.
    /// </summary>
    [Fact]
    public void ActorAndCommandsDoNotExposeTokens()
    {
        var actor = new CatalogActor(Guid.NewGuid(), "secret-bearer-token");
        var command =
            new ProductsFlow.Catalog.Application.Products.Commands.CreateProductCommand(actor, "Product", "", 1,
                "Category");
        Assert.DoesNotContain(actor.Token, actor.ToString());
        Assert.DoesNotContain(actor.Token, command.ToString());
    }

    /// <summary>
    /// Освобождает контейнер зависимостей теста.
    /// </summary>
    public void Dispose() => this.services.Dispose();
}
