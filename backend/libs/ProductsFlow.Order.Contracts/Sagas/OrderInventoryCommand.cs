namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Запрашивает резервирование, выделение или освобождение товаров заказа.
/// </summary>
/// <param name="CorrelationId">Идентификатор заказа и саги.</param>
/// <param name="Kind">Складская операция.</param>
/// <param name="Lines">Строки заказа для резервирования, в остальных операциях <c>null</c>.</param>
/// <param name="CompensationVersion">Версия запроса освобождения, которую должен подтвердить Inventory.</param>
public sealed record OrderInventoryCommand(
    Guid CorrelationId,
    OrderSagaCommandKind Kind,
    OrderSagaLine[]? Lines,
    int CompensationVersion = 0)
{
    /// <summary>
    /// Имя постоянной очереди складских команд в RabbitMQ.
    /// </summary>
    public const string QueueName = "inventory-order-saga";

    /// <summary>
    /// Идентифицирует складскую операцию заказа с учётом версии освобождения.
    /// </summary>
    public string IdempotencyKey =>
        $"{CorrelationId:N}:{Kind}:{(Kind == OrderSagaCommandKind.ReleaseInventory ? CompensationVersion : 0)}";
}
