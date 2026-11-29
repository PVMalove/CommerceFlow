using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Строгая команда оформления заказа v2 для BFF gRPC: требует подтверждённые
/// <see cref="CartVersion"/> и <see cref="ExpectedTotalKopecks"/> и возвращает <see cref="CheckoutExecutionResult"/>
/// с признаком идемпотентного повтора.
/// </summary>
/// <param name="Actor">Подтверждённый покупатель.</param>
/// <param name="IdempotencyKey">Ключ идемпотентности в формате UUID.</param>
/// <param name="BearerToken">Токен покупателя для запроса авторитетной цены каталога.</param>
/// <param name="PaymentMethodToken">Непрозрачный токен PSP для авторизации оплаты.</param>
/// <param name="CartVersion">Подтверждённая покупателем версия корзины.</param>
/// <param name="ExpectedTotalKopecks">Подтверждённая сумма заказа в копейках.</param>
/// <param name="ExpectedCurrency">Валюта подтверждённой суммы (<c>RUB</c>).</param>
/// <param name="TenantId">Опциональный доверенный идентификатор витрины.</param>
public sealed record CheckoutVersionedCommand(
    Actor Actor,
    string IdempotencyKey,
    string BearerToken,
    string PaymentMethodToken,
    Guid CartVersion,
    long ExpectedTotalKopecks,
    string ExpectedCurrency,
    string? TenantId = null) : ICommand<CheckoutExecutionResult>
{
    /// <summary>
    /// Возвращает безопасное описание команды без токенов и ключа идемпотентности.
    /// </summary>
    /// <returns>Тип команды и идентификатор покупателя.</returns>
    public override string ToString() => $"CheckoutVersionedCommand {{ UserId = {Actor?.Id ?? Guid.Empty} }}";
}
