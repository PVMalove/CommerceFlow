using ProductsFlow.Order.Domain;
using ProductsFlow.Order.Domain.Aggregates;
using ProductsFlow.Order.Domain.DomainServices;

namespace ProductsFlow.Order.Domain.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: CheckoutFingerprint.
/// </summary>
public class CheckoutFingerprintTests
{
    /// <summary>
    /// Проверяет совместимость отпечатка с Python и его изменение при изменении количества.
    /// </summary>
    [Fact]
    public void MatchesPythonCanonicalSerializationAndChangesWithQuantity()
    {
        var cart = Cart.Create(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch).Value;
        var line = cart.AddLine(Guid.Parse("00000000-0000-0000-0000-000000000001"),
            Guid.Parse("00000000-0000-0000-0000-000000000002"), 3, DateTimeOffset.UnixEpoch).Value;
        Assert.Equal("e5e7db25356d10d1d4a271a912782fbe1349fe59c943a51ac307734898c25d1d",
            CheckoutFingerprint.Compute(cart.Lines));
        cart.UpdateLineQuantity(line.Id, 4);
        Assert.NotEqual("e5e7db25356d10d1d4a271a912782fbe1349fe59c943a51ac307734898c25d1d",
            CheckoutFingerprint.Compute(cart.Lines));
    }

    /// <summary>
    /// Проверяет независимость отпечатка корзины от порядка строк.
    /// </summary>
    [Fact]
    public void FingerprintDoesNotDependOnLineOrder()
    {
        var cart = Cart.Create(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch).Value;
        _ = cart.AddLine(Guid.NewGuid(), Guid.NewGuid(), 1, DateTimeOffset.UnixEpoch).Value;
        _ = cart.AddLine(Guid.NewGuid(), Guid.NewGuid(), 2, DateTimeOffset.UnixEpoch).Value;
        Assert.Equal(CheckoutFingerprint.Compute(cart.Lines), CheckoutFingerprint.Compute(cart.Lines.Reverse()));
    }
}
