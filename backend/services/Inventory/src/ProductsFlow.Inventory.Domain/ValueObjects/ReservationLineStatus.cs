namespace ProductsFlow.Inventory.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты доменной операции.
/// </summary>
public enum ReservationLineStatus
{
    /// <summary>
    /// Товар подтверждён резервированием.
    /// </summary>
    Confirmed,

    /// <summary>
    /// Товар недоступен в нужном количестве.
    /// </summary>
    Unavailable
}
