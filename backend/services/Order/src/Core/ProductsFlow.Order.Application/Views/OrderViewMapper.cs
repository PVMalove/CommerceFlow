using ProductsFlow.Order.Domain.Services;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Application.Views;

/// <summary>
/// Проецирует агрегат <see cref="OrderAggregate"/> в неизменяемый <see cref="OrderView"/> без утечки доменных коллекций.
/// </summary>
public sealed class OrderViewMapper
{
    /// <summary>
    /// Преобразует агрегат заказа в прикладное представление.
    /// </summary>
    /// <param name="order">Агрегат заказа.</param>
    /// <returns>Прикладное представление <see cref="OrderView"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="order"/> равен <c>null</c>.</exception>
    public OrderView Map(OrderAggregate order)
    {
        ArgumentNullException.ThrowIfNull(order);

        var lineViews = new OrderLineView[order.Lines.Count];
        for (var index = 0; index < order.Lines.Count; index++)
        {
            var line = order.Lines[index];
            var lineTotal = line.LineTotal();
            var unitPriceKopecks = line.UnitPriceKopecks();
            lineViews[index] = new OrderLineView(
                line.Id.Value,
                line.ProductId.Value,
                line.Quantity.Value,
                line.UnitPrice.Value,
                lineTotal.IsSuccess ? lineTotal.Value.Value : 0m,
                unitPriceKopecks.IsSuccess ? unitPriceKopecks.Value : 0L);
        }

        var totalResult = OrderPricingService.CalculateTotal(order.Lines);
        var totalAmount = totalResult.IsSuccess ? totalResult.Value.Value : 0m;
        var kopecksResult = totalResult.IsSuccess ? totalResult.Value.ToKopecks() : default;
        var totalKopecks = totalResult.IsSuccess && kopecksResult.IsSuccess ? kopecksResult.Value : 0L;

        return new OrderView(
            order.Id.Value,
            order.UserId.Value,
            order.Status,
            order.Step,
            lineViews,
            totalAmount,
            totalKopecks,
            order.FailureReason,
            order.CreatedAtUtc,
            order.PaymentAuthorizationId?.Value);
    }
}
