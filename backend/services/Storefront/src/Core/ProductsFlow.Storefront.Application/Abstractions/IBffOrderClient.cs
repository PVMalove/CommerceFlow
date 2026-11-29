using ProductsFlow.Order.Contracts.Grpc;
using ProtoOrder = ProductsFlow.Order.Contracts.Grpc.Order;

namespace ProductsFlow.Storefront.Application.Abstractions;

/// <summary>
/// Клиентский порт к внутреннему gRPC-сервису <c>OrderCustomerService</c>.
/// </summary>
public interface IBffOrderClient
{
    /// <summary>Читает текущую серверную корзину покупателя.</summary>
    Task<Cart> GetCartAsync(string orderBearerToken, string tenantId, CancellationToken cancellationToken);

    /// <summary>Добавляет товар в корзину покупателя.</summary>
    Task<Cart> AddCartLineAsync(
        AddCartLineRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken);

    /// <summary>Обновляет количество товара в строке корзины.</summary>
    Task<Cart> UpdateCartLineQuantityAsync(
        UpdateCartLineQuantityRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken);

    /// <summary>Удаляет строку корзины.</summary>
    Task RemoveCartLineAsync(
        RemoveCartLineRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken);

    /// <summary>Запрашивает авторитетную предварительную сумму заказа для указанной версии корзины.</summary>
    Task<CheckoutQuote> GetCheckoutQuoteAsync(
        GetCheckoutQuoteRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken);

    /// <summary>Оформляет заказ по версии корзины, подтверждённой сумме и ключу идемпотентности.</summary>
    Task<CheckoutResponse> CheckoutAsync(
        CheckoutRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken);

    /// <summary>Читает зафиксированный результат checkout по ключу идемпотентности.</summary>
    Task<ProtoOrder> GetCheckoutResultAsync(
        GetCheckoutResultRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken);

    /// <summary>Читает заказ по идентификатору.</summary>
    Task<ProtoOrder> GetOrderAsync(
        GetOrderRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken);

    /// <summary>Отменяет заказ по идентификатору.</summary>
    Task<ProtoOrder> CancelOrderAsync(
        CancelOrderRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken);
}
