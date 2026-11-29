using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Support.Persistence.Postgres;

/// <summary>
/// Адаптер <see cref="IOutboxRetentionPruner"/> для батчевой очистки обработанных записей
/// <c>support.telegram_webhook_updates</c> через <see cref="ISupportTelegramWebhookStore"/>.
/// </summary>
/// <param name="store">Хранилище Telegram Webhook-очереди.</param>
public sealed class SupportTelegramWebhookRetentionPruner(
    ISupportTelegramWebhookStore store) : IOutboxRetentionPruner
{
    /// <inheritdoc />
    public string TargetName => "support.telegram_webhook_updates";

    /// <inheritdoc />
    public Task<int> PruneAsync(
        DateTimeOffset olderThanUtc,
        int batchSize,
        CancellationToken cancellationToken = default) =>
        store.PruneProcessedAsync(olderThanUtc, batchSize, cancellationToken);
}
