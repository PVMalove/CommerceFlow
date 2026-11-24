namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Запускает сагу оформления; CorrelationId равен идентификатору заказа.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа.</param>
/// <param name="Lines">Снимок позиций и цен.</param>
/// <param name="PaymentMethodToken">Токен платёжного провайдера; не номер карты.</param>
public sealed record StartOrderSaga(Guid CorrelationId, OrderSagaLine[] Lines, string PaymentMethodToken)
{
    /// <inheritdoc />
    public override string ToString() => $"StartOrderSaga {{ CorrelationId = {CorrelationId} }}";
}
