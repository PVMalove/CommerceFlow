using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Catalog.Host.SearchWorker;

/// <summary>
/// Обработчик событий поисковой проекции: синхронизирует OpenSearch и локальное хранилище владельцев
/// (<see cref="IOwnerSearchStateStore"/>) по правилу deny-by-default (без HTTP-вызовов к Identity!).
/// </summary>
public sealed class CatalogSearchEventProcessor(
    CatalogSearchEventParser parser,
    IProductSearchIndexer indexer,
    IOwnerSearchStateStore ownerStateStore)
{
    /// <summary>
    /// Разбирает и идемпотентно применяет входящее событие RabbitMQ в OpenSearch.
    /// </summary>
    /// <param name="message">Входящее сообщение AMQP.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после успешной индексации/обновления.</returns>
    public async Task ProcessAsync(IncomingEvent message, CancellationToken cancellationToken = default)
    {
        var parsed = parser.Parse(message);
        if (parsed.Ignored)
        {
            return;
        }

        if (parsed.Snapshot is { } snapshot)
        {
            // Deny-by-default: пока Identity не подтвердил активность владельца, товар скрыт в поиске.
            var ownerState = await ownerStateStore.GetAsync(snapshot.UserId, cancellationToken);
            var ownerIsActive = ownerState?.IsActive ?? false;
            await indexer.IndexAsync(snapshot, ownerIsActive, cancellationToken);
            return;
        }

        if (parsed.Tombstone is { } tombstone)
        {
            await indexer.DeleteAsync(tombstone, cancellationToken);
            return;
        }

        if (parsed.OwnerState is { } state)
        {
            await ownerStateStore.UpsertAsync(state, cancellationToken);
            var current = await ownerStateStore.GetAsync(state.UserId, cancellationToken);
            if (current is not null)
            {
                await indexer.SetOwnerActiveAsync(current.UserId, current.IsActive, current.LastAppliedOutboxId, cancellationToken);
            }
        }
    }
}
