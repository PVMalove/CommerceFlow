using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Views;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Запрос восстановления ранее зафиксированного заказа по исходному <paramref name="IdempotencyKey"/>
/// без повторной передачи PSP-токена и без обращений к Catalog/Payment.
/// </summary>
/// <param name="Actor">Подтверждённый покупатель.</param>
/// <param name="IdempotencyKey">Исходный ключ идемпотентности checkout (UUID).</param>
/// <param name="TenantId">Опциональный доверенный контекст витрины.</param>
public sealed record GetCheckoutResultQuery(
    Actor Actor,
    string IdempotencyKey,
    string? TenantId = null) : IQuery<OrderView>
{
    /// <inheritdoc />
    public override string ToString() => $"GetCheckoutResultQuery {{ UserId = {Actor?.Id ?? Guid.Empty} }}";
}
