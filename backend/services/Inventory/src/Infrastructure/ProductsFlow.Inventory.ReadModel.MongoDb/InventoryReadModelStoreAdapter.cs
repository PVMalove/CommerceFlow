using ProductsFlow.Inventory.Application.Abstractions;
using ProductsFlow.Inventory.ReadModel.MongoDb.Documents;

namespace ProductsFlow.Inventory.ReadModel.MongoDb;

/// <summary>
/// Адаптер, связывающий узкие CQRS-порты <see cref="IInventoryReadModelReader"/> и <see cref="IInventoryReadModelProjector"/>
/// прикладного слоя с хранилищем документных проекций <see cref="IInventoryReadModelStore"/>.
/// </summary>
/// <param name="store">Хранилище документов MongoDB.</param>
public sealed class InventoryReadModelStoreAdapter(IInventoryReadModelStore store)
    : IInventoryReadModelReader, IInventoryReadModelProjector
{
    /// <inheritdoc />
    public async Task<InventoryStockReadView?> GetStockByProductIdAsync(
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        var doc = await store.GetStockByProductIdAsync(productId, cancellationToken);
        return doc is null
            ? null
            : new InventoryStockReadView(doc.ProductId, doc.Quantity, doc.Reserved, doc.Available, doc.ProjectionVersion, doc.UpdatedAtUtc);
    }

    /// <inheritdoc />
    public async Task<InventoryReservationReadView?> GetReservationByOrderIdAsync(
        Guid orderId,
        CancellationToken cancellationToken = default)
    {
        var doc = await store.GetReservationByOrderIdAsync(orderId, cancellationToken);
        return doc is null
            ? null
            : new InventoryReservationReadView(
                doc.OrderId,
                doc.Status,
                doc.ExpiresAtUtc,
                doc.Lines.Select(line => new InventoryReservationLineReadView(line.ProductId, line.RequestedQuantity, line.Status)).ToArray(),
                doc.ProjectionVersion,
                doc.UpdatedAtUtc);
    }

    /// <inheritdoc />
    public Task UpsertStockAsync(InventoryStockReadView view, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(view);
        var doc = new InventoryStockDocument(
            view.ProductId, view.Quantity, view.Reserved, view.Available, view.ProjectionVersion, view.UpdatedAtUtc);
        return store.UpsertStockAsync(doc, cancellationToken);
    }

    /// <inheritdoc />
    public Task UpsertReservationAsync(InventoryReservationReadView view, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(view);
        var doc = new InventoryReservationDocument(
            view.OrderId,
            view.Status,
            view.ExpiresAtUtc,
            view.Lines.Select(line => new InventoryReservationLineDocument(line.ProductId, line.RequestedQuantity, line.Status)).ToArray(),
            view.ProjectionVersion,
            view.UpdatedAtUtc);
        return store.UpsertReservationAsync(doc, cancellationToken);
    }
}
