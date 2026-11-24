namespace ProductsFlow.Kernel.Platform.Outbox;

/// <summary>
/// Снимок обработанной команды для дедупликации и трассировки.
/// </summary>
/// <param name="CommandId">Идентификатор команды для транспортной дедупликации.</param>
/// <param name="CommandType">Версионированное имя команды.</param>
/// <param name="CausationId">Идентификатор сообщения, вызвавшего событие или команду.</param>
/// <param name="CorrelationId">Идентификатор процесса; для саги совпадает с идентификатором заказа.</param>
/// <param name="TraceContext">Контекст распределённой трассировки либо <c>null</c>.</param>
/// <param name="ProcessedAt">Время регистрации сообщения в inbox.</param>
public sealed record InboxMessage(
    Guid CommandId,
    string CommandType,
    Guid CausationId,
    string CorrelationId,
    string? TraceContext,
    DateTimeOffset ProcessedAt);
