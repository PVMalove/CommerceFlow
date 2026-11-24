using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.ReadModels.Projections;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Catalog.Host.ReadModelWorker;

/// <summary>
/// Маршрутизирует разобранные события 4 микросервисов (<c>Catalog</c>, <c>Identity</c>, <c>Inventory</c>, <c>Order</c>)
/// в CQRS-проекторы и <see cref="ICatalogProductCardProjector"/> выделенной PostgreSQL Read-Model БД.
/// </summary>
public sealed class CatalogReadModelEventProcessor(
    CatalogReadModelEventParser parser,
    ICommandHandler<ProjectProductCatalogSnapshotCommand> catalogHandler,
    ICommandHandler<ProjectInventoryStockCommand> inventoryHandler,
    ICommandHandler<ProjectOrderSalesCommand> orderHandler,
    ICatalogProductCardProjector projector)
{
    /// <summary>
    /// Разбирает и атомарно применяет входящее событие в PostgreSQL Read-Model БД.
    /// </summary>
    /// <param name="message">Входящая доставка RabbitMQ.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после атомарного обновления проекции.</returns>
    public async Task ProcessAsync(IncomingEvent message, CancellationToken cancellationToken = default)
    {
        var parsed = parser.Parse(message);
        if (parsed.Ignored)
        {
            return;
        }

        if (parsed.CatalogSnapshot is { } snapshotCommand)
        {
            var result = await catalogHandler.Handle(snapshotCommand, cancellationToken);
            if (result.IsFailure)
            {
                throw new InvalidOperationException($"Read-model catalog projection failed: {result.Error.Code}");
            }

            return;
        }

        if (parsed.ImageMetadata is { } image)
        {
            if (image.TenantId is { } tenantId)
            {
                await projector.ApplyImageMetadataInTenantAsync(
                    tenantId, image.ProductId, image.ImageS3Key, image.ImageUpdatedAtUtc, cancellationToken);
            }
            else
            {
                await projector.ApplyImageMetadataAsync(
                    image.ProductId, image.ImageS3Key, image.ImageUpdatedAtUtc, cancellationToken);
            }

            return;
        }

        if (parsed.OwnerState is { } owner)
        {
            await projector.ApplyOwnerStateAsync(
                owner.OwnerId,
                owner.Role,
                owner.IsActive,
                owner.OutboxVersion,
                cancellationToken);
            return;
        }

        if (parsed.InventoryStock is { } inventoryCommand)
        {
            var result = await inventoryHandler.Handle(inventoryCommand, cancellationToken);
            if (result.IsFailure)
            {
                throw new InvalidOperationException($"Read-model inventory projection failed: {result.Error.Code}");
            }

            return;
        }

        if (parsed.OrderSales is { Count: > 0 } salesCommands)
        {
            for (var index = 0; index < salesCommands.Count; index++)
            {
                var result = await orderHandler.Handle(salesCommands[index], cancellationToken);
                if (result.IsFailure)
                {
                    throw new InvalidOperationException($"Read-model order projection failed: {result.Error.Code}");
                }
            }
        }
    }
}
