using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Host.Api.Authentication;

namespace ProductsFlow.Order.Host.Api.Endpoints.Orders.Checkout;

/// <summary>
/// HTTP-запрос оформления серверной корзины (<c>POST /api/v1/orders/checkout</c>).
/// Поддерживает передачу ключа идемпотентности через заголовок <c>Idempotency-Key</c> либо поле тела <c>idempotency_key</c>.
/// </summary>
/// <param name="PaymentMethodToken">Токен платёжного метода PSP (не номер карты, не журналируется).</param>
/// <param name="IdempotencyKey">Опциональный ключ идемпотентности в теле запроса (приоритет у заголовка <c>Idempotency-Key</c>).</param>
internal sealed record CheckoutRequest(string? PaymentMethodToken = null, string? IdempotencyKey = null)
{
    public CheckoutCommand ToCommand(AuthenticatedOrderActor actor, string? headerIdempotencyKey)
    {
        var resolvedKey = !string.IsNullOrWhiteSpace(headerIdempotencyKey)
            ? headerIdempotencyKey.Trim()
            : IdempotencyKey?.Trim() ?? string.Empty;

        return new CheckoutCommand(actor.Actor, resolvedKey, actor.BearerToken, PaymentMethodToken ?? string.Empty);
    }

    public override string ToString() => "CheckoutRequest { [redacted] }";
}
