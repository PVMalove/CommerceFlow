namespace ProductsFlow.Support.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты обращения.
/// </summary>
public enum TicketStatus
{
    /// <summary>
    /// Обращение открыто и ожидает обработки.
    /// </summary>
    Open,

    /// <summary>
    /// Обращение обрабатывается.
    /// </summary>
    InProgress,

    /// <summary>
    /// Решение предоставлено; ответ автора может открыть обращение повторно.
    /// </summary>
    Resolved,

    /// <summary>
    /// Обращение закрыто.
    /// </summary>
    Closed
}
