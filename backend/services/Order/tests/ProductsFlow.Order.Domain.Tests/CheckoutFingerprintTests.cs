using ProductsFlow.Order.Domain.Aggregates;
using ProductsFlow.Order.Domain.Services;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Tests;

/// <summary>
/// Проверки детерминированного отпечатка корзины <see cref="CheckoutFingerprint"/> без зависимости от <c>System.Text.Json</c>.
/// </summary>
public sealed class CheckoutFingerprintTests
{
    /// <summary>
    /// Проверяет совместимость отпечатка с канонической сериализацией Python и его изменение при смене количества.
    /// </summary>
    [Fact]
    public void MatchesPythonCanonicalSerializationAndChangesWithQuantity()
    {
        var cart = Cart.Create(CartId.NewId(), CustomerId.Create(Guid.NewGuid()).Value, DateTimeOffset.UnixEpoch).Value;
        var line = cart.AddLine(
            CartLineId.Create(Guid.Parse("00000000-0000-0000-0000-000000000001")).Value,
            ProductId.Create(Guid.Parse("00000000-0000-0000-0000-000000000002")).Value,
            LineQuantity.Create(3).Value,
            DateTimeOffset.UnixEpoch).Value;

        Assert.Equal("e5e7db25356d10d1d4a271a912782fbe1349fe59c943a51ac307734898c25d1d",
            CheckoutFingerprint.Compute(cart.Lines));

        Assert.True(cart.UpdateLineQuantity(line.Id, LineQuantity.Create(4).Value).IsSuccess);
        Assert.NotEqual("e5e7db25356d10d1d4a271a912782fbe1349fe59c943a51ac307734898c25d1d",
            CheckoutFingerprint.Compute(cart.Lines));
    }

    /// <summary>
    /// Проверяет независимость отпечатка корзины от порядка строк.
    /// </summary>
    [Fact]
    public void FingerprintDoesNotDependOnLineOrder()
    {
        var cart = Cart.Create(CartId.NewId(), CustomerId.Create(Guid.NewGuid()).Value, DateTimeOffset.UnixEpoch).Value;
        _ = cart.AddLine(CartLineId.NewId(), ProductId.Create(Guid.NewGuid()).Value, LineQuantity.Create(1).Value,
            DateTimeOffset.UnixEpoch).Value;
        _ = cart.AddLine(CartLineId.NewId(), ProductId.Create(Guid.NewGuid()).Value, LineQuantity.Create(2).Value,
            DateTimeOffset.UnixEpoch).Value;
        Assert.Equal(CheckoutFingerprint.Compute(cart.Lines), CheckoutFingerprint.Compute(cart.Lines.Reverse()));
    }
}
