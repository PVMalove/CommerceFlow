using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Errors;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Entities;

/// <summary>
/// Неизменяемая дочерняя сущность товарной строки заказа с ценой в <see cref="Money"/> (<see cref="decimal"/>).
/// </summary>
public sealed class OrderLine : Entity<OrderLineId>
{
    private OrderLine(OrderLineId id, ProductId productId, LineQuantity quantity, Money unitPrice)
        : base(id)
    {
        ProductId = productId;
        Quantity = quantity;
        UnitPrice = unitPrice;
    }

    /// <summary>
    /// Строго типизированный идентификатор товара.
    /// </summary>
    public ProductId ProductId
    {
        get;
    }

    /// <summary>
    /// Положительное количество единиц товара.
    /// </summary>
    public LineQuantity Quantity
    {
        get;
    }

    /// <summary>
    /// Неотрицательная точная цена единицы товара в рублях (<see cref="decimal"/>).
    /// </summary>
    public Money UnitPrice
    {
        get;
    }

    /// <summary>
    /// Создаёт строку заказа с проверкой всех доменных Value Objects.
    /// </summary>
    /// <param name="id">Непустой идентификатор строки заказа.</param>
    /// <param name="productId">Непустой идентификатор товара.</param>
    /// <param name="quantity">Положительное количество единиц товара.</param>
    /// <param name="unitPrice">Неотрицательная цена единицы товара в рублях.</param>
    /// <returns>Корректная строка заказа либо ошибка <c>invalid_order_line</c>.</returns>
    public static Result<OrderLine, DomainError> Create(
        OrderLineId id,
        ProductId productId,
        LineQuantity quantity,
        Money unitPrice)
    {
        if (id.IsEmpty || productId.IsEmpty || quantity.IsEmpty || unitPrice.Value < 0m)
        {
            return Result.Failure<OrderLine, DomainError>(OrderErrors.InvalidOrderLine());
        }

        return Result.Success<OrderLine, DomainError>(new OrderLine(id, productId, quantity, unitPrice));
    }

    /// <summary>
    /// Создаёт строку заказа из примитивов границы интеграции/БД с ценой в копейках.
    /// </summary>
    /// <param name="id">Идентификатор строки заказа.</param>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="quantity">Положительное количество единиц товара.</param>
    /// <param name="unitPriceKopecks">Неотрицательная цена единицы товара в копейках.</param>
    /// <returns>Корректная строка заказа либо ошибка <c>invalid_order_line</c>.</returns>
    public static Result<OrderLine, DomainError> CreateFromKopecks(
        Guid id,
        Guid productId,
        int quantity,
        long unitPriceKopecks)
    {
        var lineIdResult = OrderLineId.Create(id);
        var productIdResult = ProductId.Create(productId);
        var quantityResult = LineQuantity.Create(quantity);
        var priceResult = Money.FromKopecks(unitPriceKopecks);

        if (lineIdResult.IsFailure || productIdResult.IsFailure || quantityResult.IsFailure || priceResult.IsFailure)
        {
            return Result.Failure<OrderLine, DomainError>(OrderErrors.InvalidOrderLine());
        }

        return Result.Success<OrderLine, DomainError>(
            new OrderLine(lineIdResult.Value, productIdResult.Value, quantityResult.Value, priceResult.Value));
    }

    /// <summary>
    /// Вычисляет точную стоимость строки (<c>UnitPrice * Quantity</c>) в рублях (<see cref="Money"/>).
    /// </summary>
    /// <returns>Стоимость строки либо ошибка переполнения <c>money_overflow</c>.</returns>
    public Result<Money, DomainError> LineTotal() => UnitPrice.Multiply(Quantity);

    /// <summary>
    /// Переводит цену единицы товара в целые копейки по правилу <see cref="MidpointRounding.AwayFromZero"/>.
    /// </summary>
    /// <returns>Цена единицы в копейках либо ошибка <c>money_overflow</c>.</returns>
    public Result<long, DomainError> UnitPriceKopecks() => UnitPrice.ToKopecks();
}
