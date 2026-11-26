using ProductsFlow.Order.Domain.Aggregates;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Tests;

/// <summary>
/// Проверки инвариантов фабрик агрегатов <see cref="Cart"/>, <see cref="Aggregates.Order"/> и сущности <see cref="OrderLine"/>.
/// </summary>
public sealed class CreationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    /// <summary>
    /// Проверяет отказ от создания агрегатов и строк с пустыми идентификаторами или <c>default(DateTimeOffset)</c>.
    /// </summary>
    [Fact]
    public void EmptyIdentifiersAndDefaultTimestampsReturnValidationErrors()
    {
        Assert.Equal("invalid_cart_identity",
            Cart.Create(default, CustomerId.Create(Guid.NewGuid()).Value, Now).Error.Code);
        Assert.Equal("invalid_cart_identity",
            Cart.Create(CartId.NewId(), default, Now).Error.Code);
        Assert.Equal("invalid_timestamp",
            Cart.Create(CartId.NewId(), CustomerId.Create(Guid.NewGuid()).Value, default).Error.Code);

        Assert.True(OrderLine.Create(default, ProductId.Create(Guid.NewGuid()).Value, LineQuantity.Create(1).Value,
            Money.Zero).IsFailure);
        Assert.True(OrderLine.Create(OrderLineId.NewId(), default, LineQuantity.Create(1).Value, Money.Zero).IsFailure);
        Assert.True(OrderLine.CreateFromKopecks(Guid.Empty, Guid.NewGuid(), 1, 100).IsFailure);
        Assert.True(OrderLine.CreateFromKopecks(Guid.NewGuid(), Guid.Empty, 1, 100).IsFailure);

        var line = OrderLine.CreateFromKopecks(Guid.NewGuid(), Guid.NewGuid(), 1, 100).Value;
        Assert.Equal("invalid_order",
            Aggregates.Order.Create(default, CustomerId.Create(Guid.NewGuid()).Value, [line], Now).Error.Code);
        Assert.Equal("invalid_order", Aggregates.Order.Create(OrderId.NewId(), default, [line], Now).Error.Code);
        Assert.Equal("invalid_timestamp",
            Aggregates.Order.Create(OrderId.NewId(), CustomerId.Create(Guid.NewGuid()).Value, [line], default).Error
                .Code);
    }

    /// <summary>
    /// Проверяет непустой состав заказа, уникальность строк/товаров и защитное копирование входного списка.
    /// </summary>
    [Fact]
    public void OrderRejectsEmptyOrDuplicateLinesAndSnapshotsTheInput()
    {
        var user = CustomerId.Create(Guid.NewGuid()).Value;
        Assert.True(Aggregates.Order.Create(OrderId.NewId(), user, null, Now).IsFailure);
        Assert.True(Aggregates.Order.Create(OrderId.NewId(), user, [], Now).IsFailure);
        Assert.True(Aggregates.Order.Create(OrderId.NewId(), user, [null!], Now).IsFailure);

        var first = OrderLine.CreateFromKopecks(Guid.NewGuid(), Guid.NewGuid(), 1, 100).Value;
        var duplicateId = OrderLine.Create(first.Id, ProductId.Create(Guid.NewGuid()).Value,
            LineQuantity.Create(1).Value, Money.Zero).Value;
        var duplicateProduct =
            OrderLine.Create(OrderLineId.NewId(), first.ProductId, LineQuantity.Create(1).Value, Money.Zero).Value;

        Assert.True(Aggregates.Order.Create(OrderId.NewId(), user, [first, duplicateId], Now).IsFailure);
        Assert.True(Aggregates.Order.Create(OrderId.NewId(), user, [first, duplicateProduct], Now).IsFailure);

        var lines = new List<OrderLine> { first };
        var order = Aggregates.Order.Create(OrderId.NewId(), user, lines, Now).Value;
        lines.Clear();
        Assert.Same(first, Assert.Single(order.Lines));
        Assert.Equal(Now, order.CreatedAtUtc);
    }

    /// <summary>
    /// Проверяет положительное количество и неотрицательную цену строки заказа.
    /// </summary>
    [Fact]
    public void OrderLineRejectsInvalidQuantityAndPrice()
    {
        Assert.True(OrderLine.CreateFromKopecks(Guid.NewGuid(), Guid.NewGuid(), 0, 100).IsFailure);
        Assert.True(OrderLine.CreateFromKopecks(Guid.NewGuid(), Guid.NewGuid(), -1, 100).IsFailure);
        Assert.True(OrderLine.CreateFromKopecks(Guid.NewGuid(), Guid.NewGuid(), 1, -1).IsFailure);
        Assert.True(OrderLine.CreateFromKopecks(Guid.NewGuid(), Guid.NewGuid(), 1, 0).IsSuccess);
        Assert.True(OrderLine.Create(OrderLineId.NewId(), ProductId.Create(Guid.NewGuid()).Value, default, Money.Zero)
            .IsFailure);
    }
}
