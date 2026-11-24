namespace ProductsFlow.Kernel.Platform.EventSourcing;

/// <summary>
/// Определяет поток сочетанием вида агрегата и его идентификатора в пределах базы сервиса.
/// </summary>
/// <param name="AggregateType">Непустое стабильное имя вида агрегата длиной не более 200 символов.</param>
/// <param name="AggregateId">Непустой идентификатор агрегата.</param>
public sealed record EventStreamId(string AggregateType, Guid AggregateId);
