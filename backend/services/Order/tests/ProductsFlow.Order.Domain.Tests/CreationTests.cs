using ProductsFlow.Order.Domain.Aggregates;
using ProductsFlow.Order.Domain.Entities;

namespace ProductsFlow.Order.Domain.Tests;

/// <summary>
/// Проверки инвариантов фабрик корзины и заказа.
/// </summary>
public class CreationTests
{
    /// <summary>
    /// Проверяет отказ от создания агрегатов с пустыми идентификаторами.
    /// </summary>
    [Fact]
    public void EmptyIdentifiersReturnValidationErrors()
    {
        Assert.Equal("invalid_cart_identity",
            Cart.Create(Guid.Empty, Guid.NewGuid(), DateTimeOffset.UnixEpoch).Error.Code);
        Assert.True(Cart.Create(Guid.NewGuid(), Guid.Empty, DateTimeOffset.UnixEpoch).IsFailure);
        Assert.True(OrderLine.Create(Guid.Empty, Guid.NewGuid(), 1, 100).IsFailure);
        Assert.True(OrderLine.Create(Guid.NewGuid(), Guid.Empty, 1, 100).IsFailure);
        var line = OrderLine.Create(Guid.NewGuid(), Guid.NewGuid(), 1, 100).Value;
        Assert.Equal("invalid_order", Aggregates.Order.Create(Guid.Empty, Guid.NewGuid(), [line]).Error.Code);
        Assert.True(Aggregates.Order.Create(Guid.NewGuid(), Guid.Empty, [line]).IsFailure);
    }

    /// <summary>
    /// Проверяет непустой состав заказа и уникальность строк и товаров.
    /// </summary>
    [Fact]
    public void OrderRejectsEmptyOrDuplicateLinesAndSnapshotsTheInput()
    {
        var user = Guid.NewGuid();
        Assert.True(Aggregates.Order.Create(Guid.NewGuid(), user, null).IsFailure);
        Assert.True(Aggregates.Order.Create(Guid.NewGuid(), user, []).IsFailure);
        Assert.True(Aggregates.Order.Create(Guid.NewGuid(), user, [null!]).IsFailure);
        var first = OrderLine.Create(Guid.NewGuid(), Guid.NewGuid(), 1, 100).Value;
        var duplicateId = OrderLine.Create(first.Id, Guid.NewGuid(), 1, 100).Value;
        var duplicateProduct = OrderLine.Create(Guid.NewGuid(), first.ProductId, 1, 100).Value;
        Assert.True(Aggregates.Order.Create(Guid.NewGuid(), user, [first, duplicateId]).IsFailure);
        Assert.True(Aggregates.Order.Create(Guid.NewGuid(), user, [first, duplicateProduct]).IsFailure);
        var lines = new List<OrderLine> { first };
        var order = Aggregates.Order.Create(Guid.NewGuid(), user, lines, DateTimeOffset.UnixEpoch).Value;
        lines.Clear();
        Assert.Same(first, Assert.Single(order.Lines));
        Assert.Equal(DateTimeOffset.UnixEpoch, order.CreatedAt);
    }

    /// <summary>
    /// Проверяет положительное количество и неотрицательную цену строки заказа.
    /// </summary>
    [Fact]
    public void OrderLineRejectsInvalidQuantityAndPrice()
    {
        Assert.True(OrderLine.Create(Guid.NewGuid(), Guid.NewGuid(), 0, 100).IsFailure);
        Assert.True(OrderLine.Create(Guid.NewGuid(), Guid.NewGuid(), -1, 100).IsFailure);
        Assert.True(OrderLine.Create(Guid.NewGuid(), Guid.NewGuid(), 1, -1).IsFailure);
        Assert.True(OrderLine.Create(Guid.NewGuid(), Guid.NewGuid(), 1, 0).IsSuccess);
    }
}
