namespace ProductsFlow.Identity.Infrastructure.Observability;

/// <summary>Снимок SLO-метрик очередей деактивации, реактивации, сверки и outbox Identity.</summary>
/// <param name="PendingDeactivations">Количество незавершённых деактиваций.</param>
/// <param name="OldestPendingDeactivationAgeSeconds">Возраст старейшей незавершённой деактивации в секундах.</param>
/// <param name="PendingReactivations">Количество незавершённых реактиваций.</param>
/// <param name="OldestPendingReactivationAgeSeconds">Возраст старейшей незавершённой реактивации в секундах.</param>
/// <param name="PendingReconciliations">Количество незавершённых сверок Keycloak.</param>
/// <param name="UnpublishedOutboxMessages">Количество неопубликованных сообщений outbox.</param>
/// <param name="OldestUnpublishedOutboxAgeSeconds">Возраст старейшего неопубликованного сообщения outbox в секундах.</param>
public sealed record IdentitySloSnapshot(
    long PendingDeactivations,
    double OldestPendingDeactivationAgeSeconds,
    long PendingReactivations,
    double OldestPendingReactivationAgeSeconds,
    long PendingReconciliations,
    long UnpublishedOutboxMessages,
    double OldestUnpublishedOutboxAgeSeconds)
{
    /// <summary>Нулевой снимок до первого опроса БД.</summary>
    public static readonly IdentitySloSnapshot Empty = new(0, 0, 0, 0, 0, 0, 0);
}
