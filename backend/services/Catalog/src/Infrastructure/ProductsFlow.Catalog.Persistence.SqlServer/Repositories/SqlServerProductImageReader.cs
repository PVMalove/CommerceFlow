using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Domain.Entities;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;

namespace ProductsFlow.Catalog.Persistence.SqlServer.Repositories;

/// <summary>
/// Узкий ISP-читатель метаданных изображений в MS SQL Server (<see cref="IProductImageReader"/>)
/// для сценариев поиска (<c>SearchProductsQueryHandler</c>), работающий поверх пулируемого
/// <see cref="IDbContextFactory{TContext}"/> без открытия write-транзакции и без <c>ChangeTracker</c>.
/// </summary>
public sealed class SqlServerProductImageReader(IDbContextFactory<CatalogSqlServerDbContext> contextFactory)
    : IProductImageReader
{
    private static readonly Func<CatalogSqlServerDbContext, Guid, CancellationToken, Task<SqlServerProductImageRow?>>
        GetByIdCompiled = EF.CompileAsyncQuery(
            (CatalogSqlServerDbContext db, Guid productId, CancellationToken _) =>
                db.Images.AsNoTracking().SingleOrDefault(row => row.ProductId == productId));

    /// <inheritdoc />
    public async Task<ProductImage?> GetProductImageAsync(
        ProductId productId,
        CancellationToken cancellationToken = default)
    {
        if (productId.IsEmpty)
        {
            return null;
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var row = await GetByIdCompiled(context, productId.Value, cancellationToken);
        return row is null ? null : ToImage(row);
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

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await context.Images.AsNoTracking()
            .Where(row => rawIds.Contains(row.ProductId))
            .ToListAsync(cancellationToken);

        var result = new Dictionary<ProductId, ProductImage>(rows.Count);
        for (var index = 0; index < rows.Count; index++)
        {
            var image = ToImage(rows[index]);
            result[image.ProductId] = image;
        }

        return result;
    }

    private static ProductImage ToImage(SqlServerProductImageRow row)
    {
        var productId = ProductId.Create(row.ProductId);
        var contentType = ImageContentType.Create(row.ContentType);
        var sizeBytes = ImageSizeBytes.Create(row.SizeBytes);

        if (productId.IsFailure || contentType.IsFailure || sizeBytes.IsFailure)
        {
            throw new InvalidDataException($"Stored SQL Server product image row '{row.ProductId}' violates domain invariants.");
        }

        return ProductImage.Reconstitute(
            productId.Value,
            row.S3Key,
            contentType.Value,
            sizeBytes.Value,
            row.CreatedAt,
            row.UpdatedAt);
    }
}
