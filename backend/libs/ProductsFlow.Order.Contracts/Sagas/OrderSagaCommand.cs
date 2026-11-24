namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Исходящая команда участнику саги; повторные операции распознаются по IdempotencyKey.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа.</param>
/// <param name="Kind">Операция участника саги.</param>
/// <param name="Lines">Позиции для резервирования.</param>
/// <param name="AmountKopecks">Сумма авторизации в копейках.</param>
/// <param name="PaymentMethodToken">Токен для авторизации.</param>
/// <param name="AuthorizationId">Авторизация для списания, сверки или отмены.</param>
/// <param name="CompensationVersion">Версия освобождения товаров для отсечения устаревших подтверждений.</param>
public sealed record OrderSagaCommand(
    Guid CorrelationId,
    OrderSagaCommandKind Kind,
    OrderSagaLine[]? Lines,
    long AmountKopecks,
    string? PaymentMethodToken,
    Guid? AuthorizationId,
    int CompensationVersion = 0)
{
    /// <summary>
    /// Стабильный ключ операции для участника; сохраняется при повторной отправке команды.
    /// </summary>
    public string IdempotencyKey =>
        $"{CorrelationId:N}:{Kind}:{AuthorizationId:N}:{(Kind == OrderSagaCommandKind.ReleaseInventory ? CompensationVersion : 0)}";

    /// <inheritdoc />
    public override string ToString() =>
        $"OrderSagaCommand {{ CorrelationId = {CorrelationId}, Kind = {Kind}, CompensationVersion = {CompensationVersion} }}";
}
