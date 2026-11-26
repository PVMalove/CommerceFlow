namespace ProductsFlow.Inventory.Infrastructure.Transactions;

/// <summary>
/// Хранит проверенные метаданные одной транзакции без общего изменяемого состояния между запросами.
/// </summary>
public sealed class InventoryOperationContext
{
    /// <summary>
    /// Инициатор корректировки для аудита либо <c>null</c> для фоновой операции.
    /// </summary>
    public string? ActorId
    {
        get;
        internal set;
    }

    /// <summary>
    /// Разрешённый контекст трассировки для сообщений outbox либо <c>null</c>.
    /// </summary>
    public string? TraceContext
    {
        get;
        internal set;
    }
}
