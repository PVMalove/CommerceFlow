namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Результат пакетной постановки сверок для исторических деактиваций.</summary>
/// <param name="EnqueuedCount">Количество поставленных в очередь операций сверки.</param>
/// <param name="ReconciliationIds">Идентификаторы созданных операций сверки.</param>
public sealed record HistoricalReconciliationBatchView(int EnqueuedCount, IReadOnlyList<Guid> ReconciliationIds);
