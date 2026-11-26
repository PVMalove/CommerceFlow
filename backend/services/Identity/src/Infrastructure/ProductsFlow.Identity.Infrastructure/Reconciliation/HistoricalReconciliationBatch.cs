namespace ProductsFlow.Identity.Infrastructure.Reconciliation;

/// <summary>Результат пакетной постановки сверок для исторических деактиваций.</summary>
/// <param name="EnqueuedCount">Количество поставленных в очередь операций сверки.</param>
/// <param name="ReconciliationIds">Идентификаторы созданных операций сверки.</param>
public sealed record HistoricalReconciliationBatch(int EnqueuedCount, IReadOnlyList<Guid> ReconciliationIds);
