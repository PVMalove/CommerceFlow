using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Catalog.Application.Abstractions;

/// <summary>
/// Интерфейс асинхронной проекции событий из <c>Catalog</c>, <c>Identity</c>, <c>Inventory</c> и <c>Order</c>
/// в выделенную CQRS Read-Model БД (PostgreSQL).
/// Каждое обновление защищено индивидуальной версией источника (watermark) от дублей и переупорядоченной доставки.
/// </summary>
public interface ICatalogProductCardProjector
{
    /// <summary>
    /// Создаёт или обновляет часть карточки из доменного снимка <c>Catalog</c>, если <c>SearchRevision</c> новее сохранённого.
    /// </summary>
    /// <param name="snapshot">Снимок состояния товара из потока Event Sourcing.</param>
    /// <param name="cancellationToken">Токен отмены записи.</param>
    /// <returns><c>true</c>, если запись обновлена; <c>false</c> для устаревшей ревизии.</returns>
    Task<bool> UpsertCatalogSnapshotAsync(
        ProductState snapshot,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Помечает товар удалённым в Read-Model БД по tombstone-событию с проверкой <paramref name="searchRevision"/>.
    /// </summary>
    /// <param name="productId">Идентификатор удалённого товара.</param>
    /// <param name="searchRevision">Поисковая ревизия события удаления.</param>
    /// <param name="cancellationToken">Токен отмены записи.</param>
    /// <returns><c>true</c>, если карточка помечена удалённой; иначе <c>false</c>.</returns>
    Task<bool> MarkDeletedAsync(
        ProductId productId,
        SearchRevision searchRevision,
        CancellationToken cancellationToken = default);

    /// <summary>Применяет удаление только в выбранном tenant.</summary>
    Task<bool> MarkDeletedInTenantAsync(Guid tenantId, ProductId productId, SearchRevision searchRevision,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <summary>Применяет метаданные изображения только в выбранном tenant.</summary>
    Task ApplyImageMetadataInTenantAsync(Guid tenantId, ProductId productId, string? imageS3Key,
        DateTimeOffset? imageUpdatedAtUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <summary>
    /// Обновляет метаданные изображения (<c>S3Key</c>, <c>UpdatedAtUtc</c>) в карточке товара.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="imageS3Key">Ключ объекта в S3/MinIO либо <c>null</c> при удалении картинки.</param>
    /// <param name="imageUpdatedAtUtc">Время последнего изменения картинки либо <c>null</c>.</param>
    /// <param name="cancellationToken">Токен отмены записи.</param>
    /// <returns>Задача, завершающаяся после обновления карточки.</returns>
    Task ApplyImageMetadataAsync(
        ProductId productId,
        string? imageS3Key,
        DateTimeOffset? imageUpdatedAtUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Применяет изменение статуса/роли владельца из события <c>Identity</c> ко всем карточкам владельца с защитой по <paramref name="outboxVersion"/>.
    /// </summary>
    /// <param name="ownerId">Идентификатор владельца.</param>
    /// <param name="role">Новая роль владельца либо <c>null</c> для сохранения прежней.</param>
    /// <param name="isActive">Новая активность владельца либо <c>null</c> для сохранения прежней.</param>
    /// <param name="outboxVersion">Монотонный номер outbox события Identity.</param>
    /// <param name="cancellationToken">Токен отмены записи.</param>
    /// <returns>Количество обновлённых карточек.</returns>
    Task<int> ApplyOwnerStateAsync(
        OwnerId ownerId,
        string? role,
        bool? isActive,
        long outboxVersion,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Применяет актуальные складские остатки из события <c>Inventory</c> с защитой по <paramref name="inventoryVersion"/>.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="availableStock">Доступный к заказу остаток на складе.</param>
    /// <param name="reservedStock">Зарезервированный под активные заказы остаток.</param>
    /// <param name="inventoryVersion">Монотонная версия события Inventory.</param>
    /// <param name="cancellationToken">Токен отмены записи.</param>
    /// <returns><c>true</c>, если остаток обновлён; <c>false</c> для устаревшего события.</returns>
    Task<bool> ApplyInventoryStockAsync(
        ProductId productId,
        int availableStock,
        int reservedStock,
        long inventoryVersion,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Применяет завершённую продажу из события <c>Order</c> для счётчика популярности с защитой по <paramref name="orderEventVersion"/>.
    /// </summary>
    /// <param name="productId">Идентификатор проданного товара.</param>
    /// <param name="soldDelta">Количество проданных единиц в заказе.</param>
    /// <param name="soldAtUtc">Время завершения заказа в UTC.</param>
    /// <param name="orderEventVersion">Монотонная версия события Order (для идемпотентности).</param>
    /// <param name="cancellationToken">Токен отмены записи.</param>
    /// <returns><c>true</c>, если продажа учтена; <c>false</c> для дубликата или устаревшего события.</returns>
    Task<bool> ApplyOrderCompletedAsync(
        ProductId productId,
        int soldDelta,
        DateTimeOffset soldAtUtc,
        long orderEventVersion,
        CancellationToken cancellationToken = default);
}
