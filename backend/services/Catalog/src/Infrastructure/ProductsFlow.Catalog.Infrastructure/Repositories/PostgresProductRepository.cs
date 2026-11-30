using ProductsFlow.Kernel.Domain.Abstractions;
using CSharpFunctionalExtensions;
using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.DomainEvents;
using ProductsFlow.Catalog.Domain.Entities;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Catalog.Infrastructure.EventSourcing;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Catalog.Infrastructure.Persistence.Models;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.EventSourcing;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.Postgres.EntityFramework;

namespace ProductsFlow.Catalog.Infrastructure.Repositories;

/// <summary>
/// Event-Sourcing адаптер хранения товаров, изображений, аудита и доменных событий в одной транзакции PostgreSQL
/// с предкомпилированными запросами (<c>EF.CompileAsyncQuery</c>) и Source-Gen сериализацией событий.
/// </summary>
/// <param name="context">Контекст текущего unit of work.</param>
/// <param name="operation">Проверенный инициатор и контекст трассировки.</param>
/// <param name="productList">Чтение публичной витрины.</param>
/// <param name="clock">Часы аудита и метаданных изображений.</param>
/// <param name="eventStore">История агрегата в текущей физической транзакции.</param>
/// <param name="eventCodec">Версионированная Source-Gen сериализация событий товара.</param>
/// <param name="outbox">DI-адаптер записи сообщений в ту же транзакцию.</param>
public sealed class PostgresProductRepository(
    CatalogDbContext context,
    CatalogOperationContext operation,
    IProductListQuery productList,
    TimeProvider clock,
    IEventStore eventStore,
    ProductEventCodec eventCodec,
    ITransactionalEventOutbox outbox) : IProductRepository
{
    private static readonly Func<CatalogDbContext, Guid, CancellationToken, Task<ProductImageRow?>>
        GetImageByProductIdCompiled = EF.CompileAsyncQuery((CatalogDbContext db, Guid productId, CancellationToken _) =>
            db.Images.AsNoTracking().SingleOrDefault(row => row.ProductId == productId));

    private static readonly Func<CatalogDbContext, Guid, CancellationToken, Task<bool>>
        ProductExistsCompiled = EF.CompileAsyncQuery((CatalogDbContext db, Guid productId, CancellationToken _) =>
            db.Products.AsNoTracking().Any(row => row.Id == productId));

    /// <inheritdoc />
    public async Task<ProductState?> GetSnapshotAsync(
        ProductId productId, CancellationToken cancellationToken = default)
    {
        var row = await context.Products.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == productId.Value, cancellationToken);
        return row is null ? null : ProductProjection.ToState(row);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, ProductState>> GetSnapshotsBatchAsync(
        IReadOnlyCollection<ProductId> productIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        if (productIds.Count == 0)
        {
            return new Dictionary<Guid, ProductState>();
        }

        var ids = productIds.Where(id => !id.IsEmpty).Select(id => id.Value).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, ProductState>();
        }

        var rows = await context.Products.AsNoTracking()
            .Where(item => ids.Contains(item.Id))
            .ToListAsync(cancellationToken);

        var snapshots = new Dictionary<Guid, ProductState>(rows.Count);
        foreach (var row in rows)
        {
            snapshots[row.Id] = ProductProjection.ToState(row);
        }

        return snapshots;
    }

    /// <inheritdoc />
    public async Task<Product?> GetByIdAsync(
        ProductId productId,
        bool forUpdate = false,
        CancellationToken cancellationToken = default)
    {
        if (productId.IsEmpty)
        {
            return null;
        }

        if (forUpdate)
        {
            // Порядок блокировок единый во всём сервисе: сначала строка проекции, затем head потока событий.
            var row = await LockedAsync(productId.Value, cancellationToken);
            if (row is null)
            {
                return null;
            }
        }

        return await ReadHistoryAsync(productId, forUpdate, cancellationToken);
    }

    /// <inheritdoc />
    public Task<UnitResult<DomainError>> AddAsync(Product product, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(product);

        if (product.ExpectedVersion != 0 || product.Changes.Count == 0)
        {
            throw new InvalidOperationException(
                "AddAsync requires a newly created product aggregate with pending changes.");
        }

        return ExecuteAtomicAsync(async () =>
        {
            var appended = await AppendChangesAsync(product, cancellationToken);
            if (appended.IsFailure)
            {
                return UnitResult.Failure(appended.Error);
            }

            context.Products.Add(ToRow(product));
            Audit(
                product.Id.Value,
                null,
                ProductAuditAction.Created,
                $"Создан товар \"{product.Name.Value}\" (категория: {product.Category.Value}, цена: {product.Price.Value})");

            await PersistAsync(product, appended.Value, cancellationToken);
            return UnitResult.Success<DomainError>();
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<UnitResult<DomainError>> SaveAsync(Product product, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(product);

        if (product.Changes.Count == 0)
        {
            return Task.FromResult(UnitResult.Success<DomainError>());
        }

        return ExecuteAtomicAsync(async () =>
        {
            var row = await LockedAsync(product.Id.Value, cancellationToken);
            if (row is null)
            {
                return UnitResult.Failure(ProductErrors.Deleted());
            }

            var appended = await AppendChangesAsync(product, cancellationToken);
            if (appended.IsFailure)
            {
                return UnitResult.Failure(appended.Error);
            }

            AppendAuditForChanges(row, product);

            if (product.IsDeleted)
            {
                context.Products.Remove(row);
            }
            else
            {
                row.Name = product.Name.Value;
                row.Category = product.Category.Value;
                row.Description = product.Description;
                row.Price = (double)product.Price.Value;
                row.IsActive = product.IsActive;
                row.SearchRevision = product.SearchRevision.Value;
            }

            await PersistAsync(product, appended.Value, cancellationToken);
            return UnitResult.Success<DomainError>();
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ProductImage?> GetProductImageAsync(
        ProductId productId,
        CancellationToken cancellationToken = default)
    {
        if (productId.IsEmpty)
        {
            return null;
        }

        var row = await GetImageByProductIdCompiled(context, productId.Value, cancellationToken);
        return row is null ? null : PostgresProductImageReader.ToImage(row);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<ProductId, ProductImage>> GetProductImagesByIdsAsync(
        IReadOnlyList<ProductId> productIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);

        if (productIds.Count == 0)
        {
            return new Dictionary<ProductId, ProductImage>();
        }

        var rawIds = new Guid[productIds.Count];
        for (var index = 0; index < productIds.Count; index++)
        {
            rawIds[index] = productIds[index].Value;
        }

        var rows = await context.Images.AsNoTracking()
            .Where(row => rawIds.Contains(row.ProductId))
            .ToListAsync(cancellationToken);

        var result = new Dictionary<ProductId, ProductImage>(rows.Count);
        for (var index = 0; index < rows.Count; index++)
        {
            var image = PostgresProductImageReader.ToImage(rows[index]);
            result[image.ProductId] = image;
        }

        return result;
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Товар отсутствует.</exception>
    public Task<ProductImage> UpsertProductImageAsync(
        ProductImage image,
        OwnerId actorUserId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);

        return ExecuteAtomicAsync(async () =>
        {
            var productId = image.ProductId.Value;
            _ = await LockedAsync(productId, cancellationToken)
                ?? throw new InvalidOperationException("The product does not exist.");

            var row = await context.Images.SingleOrDefaultAsync(row => row.ProductId == productId, cancellationToken);
            var now = clock.GetUtcNow();
            now = now.AddTicks(-(now.Ticks % 10));

            if (row is null)
            {
                row = new ProductImageRow
                {
                    ProductId = productId,
                    TenantId = context.RequestTenantId,
                    CreatedAt = now
                };
                context.Images.Add(row);
            }

            row.S3Key = image.S3Key;
            row.ContentType = image.ContentType.Name;
            row.SizeBytes = image.SizeBytes.Value;
            row.UpdatedAt = now;

            Audit(
                productId,
                actorUserId.Value,
                ProductAuditAction.ImageUpdated,
                $"Загружена картинка товара (content_type={image.ContentType.Name}, size_bytes={image.SizeBytes.Value})");

            await context.SaveChangesAsync(cancellationToken);
            return PostgresProductImageReader.ToImage(row);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task DeleteProductImageAsync(
        ProductId productId,
        OwnerId actorUserId,
        CancellationToken cancellationToken = default)
    {
        await ExecuteAtomicAsync(async () =>
        {
            _ = await LockedAsync(productId.Value, cancellationToken);
            var row = await context.Images.SingleOrDefaultAsync(
                row => row.ProductId == productId.Value,
                cancellationToken);
            if (row is not null)
            {
                context.Images.Remove(row);
            }

            Audit(productId.Value, actorUserId.Value, ProductAuditAction.ImageDeleted, "Удалена картинка товара");
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ProductPage> ListAsync(
        int limit,
        CatalogListCursor? after = null,
        CatalogListCursor? before = null,
        string? category = null,
        decimal? minPrice = null,
        decimal? maxPrice = null,
        ProductListSortOption sort = ProductListSortOption.Newest,
        CancellationToken cancellationToken = default)
    {
        return productList.ExecuteAsync(limit, after, before, category, minPrice, maxPrice, sort, cancellationToken);
    }

    private Task<ProductRow?> LockedAsync(Guid id, CancellationToken cancellationToken)
    {
        return context.Products.Where(row => row.Id == id).ForUpdate().SingleOrDefaultAsync(cancellationToken);
    }

    private void AppendAuditForChanges(ProductRow previousRow, Product product)
    {
        var previousName = previousRow.Name;
        var previousCategory = previousRow.Category;
        var previousPrice = ProductPrice.FromDouble(previousRow.Price).Value.Value;
        var previousDescription = previousRow.Description;

        for (var index = 0; index < product.Changes.Count; index++)
        {
            switch (product.Changes[index])
            {
                case ProductUpdatedEvent updated:
                {
                    var state = updated.State;
                    var diffs = new List<string>(4);
                    if (previousName != state.Name.Value)
                    {
                        diffs.Add($"name: '{previousName}' -> '{state.Name.Value}'");
                    }

                    if (previousCategory != state.Category.Value)
                    {
                        diffs.Add($"category: '{previousCategory}' -> '{state.Category.Value}'");
                    }

                    if (previousPrice != state.Price.Value)
                    {
                        diffs.Add($"price: {previousPrice} -> {state.Price.Value}");
                    }

                    if (previousDescription != state.Description)
                    {
                        diffs.Add($"description: '{previousDescription}' -> '{state.Description}'");
                    }

                    if (diffs.Count > 0)
                    {
                        Audit(
                            product.Id.Value,
                            null,
                            ProductAuditAction.Updated,
                            $"Изменён товар \"{state.Name.Value}\": {string.Join("; ", diffs)}");
                    }

                    previousName = state.Name.Value;
                    previousCategory = state.Category.Value;
                    previousPrice = state.Price.Value;
                    previousDescription = state.Description;
                    break;
                }
                case ProductActivatedEvent activated:
                    Audit(
                        product.Id.Value,
                        null,
                        ProductAuditAction.Activated,
                        $"Товар \"{activated.State.Name.Value}\" активирован");
                    break;
                case ProductDeactivatedEvent deactivated:
                    Audit(
                        product.Id.Value,
                        null,
                        ProductAuditAction.Deactivated,
                        $"Товар \"{deactivated.State.Name.Value}\" деактивирован");
                    break;
                case ProductDeletedEvent:
                    Audit(
                        product.Id.Value,
                        null,
                        ProductAuditAction.Deleted,
                        $"Удалён товар \"{previousName}\" (категория: {previousCategory})");
                    break;
            }
        }
    }

    private Task<Result<long, DomainError>> AppendChangesAsync(Product product, CancellationToken cancellationToken)
    {
        return eventStore.AppendAsync(
            new EventStreamId(Product.AggregateTypeName, product.Id.Value),
            product.ExpectedVersion,
            eventCodec.Encode(product.Changes, operation.ActorUserId, operation.TraceContext),
            cancellationToken);
    }

    private async Task PersistAsync(Product product, long appendedVersion, CancellationToken cancellationToken)
    {
        await context.SaveChangesAsync(cancellationToken);

        List<IDomainEvent>? outboxEvents = null;
        for (var index = 0; index < product.Changes.Count; index++)
        {
            var change = product.Changes[index];
            if (change.EventTypeInfo.PublishesToOutbox)
            {
                outboxEvents ??= new List<IDomainEvent>(product.Changes.Count);
                outboxEvents.Add(context.RequestTenantId is { } tenantId
                    ? new CatalogTenantEvent(change, tenantId)
                    : change);
            }
        }

        if (outboxEvents is { Count: > 0 })
        {
            await outbox.AppendAsync(outboxEvents, operation.TraceContext, cancellationToken);
        }

        product.AcceptChanges(appendedVersion);
    }

    private async Task<T> ExecuteAtomicAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        try
        {
            return await PostgresAtomic.ExecuteAsync(context, work, cancellationToken);
        }
        catch
        {
            context.ChangeTracker.Clear();
            throw;
        }
    }

    private void Audit(Guid productId, Guid? actor, ProductAuditAction action, string description)
    {
        context.Audit.Add(new ProductAuditRow
        {
            ProductId = productId,
            TenantId = context.RequestTenantId,
            ActorUserId = (actor ?? operation.ActorUserId)?.ToString(),
            Action = action.ToActionName(),
            Description = description,
            CreatedAt = clock.GetUtcNow()
        });
    }

    private ProductRow ToRow(Product product)
    {
        return new ProductRow
        {
            Id = product.Id.Value,
            TenantId = context.RequestTenantId,
            UserId = product.OwnerId.Value,
            Name = product.Name.Value,
            Description = product.Description,
            Category = product.Category.Value,
            Price = (double)product.Price.Value,
            IsActive = product.IsActive,
            SearchRevision = product.SearchRevision.Value,
            CreatedAt = product.CreatedAtUtc
        };
    }

    private async Task<Product?> ReadHistoryAsync(
        ProductId productId,
        bool forUpdate,
        CancellationToken cancellationToken)
    {
        if (context.RequestTenantId.HasValue && !forUpdate
                                             && !await context.Products.AsNoTracking()
                                                 .AnyAsync(row => row.Id == productId.Value, cancellationToken))
        {
            return null;
        }

        var stream = await eventStore.ReadAsync(
            new EventStreamId(Product.AggregateTypeName, productId.Value),
            forUpdate,
            cancellationToken);
        if (stream is null)
        {
            if (await ProductExistsCompiled(context, productId.Value, cancellationToken))
            {
                throw new InvalidDataException(
                    "Product history is missing. Run --import-product-history before using legacy Catalog data.");
            }

            return null;
        }

        var product = eventCodec.Restore(stream);
        return product.IsDeleted ? null : product;
    }
}
