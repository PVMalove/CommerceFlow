using System.Data;
using System.Diagnostics;
using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Catalog.ReadModel.Postgres.Routing;
using ProductsFlow.Catalog.ReadModel.Postgres.Schema;
using ProductsFlow.Kernel.Domain.Pagination;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.ReadModel.Postgres;

/// <summary>
/// Высокопроизводительный читатель выделенной PostgreSQL Read-Model БД (<c>catalog_product_cards</c>)
/// на базе <b>Dapper</b> поверх маршрутизатора primary/read-replica и tenant-шардов (<see cref="ICatalogReadModelShardRouter"/>)
/// без <c>EF Core ChangeTracker</c> и без HTTP-вызовов.
/// </summary>
public sealed class PostgresCatalogProductCardReader(
    ICatalogReadModelShardRouter router,
    IOptionsMonitor<CatalogReadModelPostgresOptions> optionsMonitor,
    CatalogReadModelMetrics metrics) : ICatalogProductCardReader
{
    /// <inheritdoc />
    public Task<CatalogProductCardRecord?> GetByIdAsync(
        ProductId productId,
        CancellationToken cancellationToken = default) =>
        GetByIdCoreAsync(null, productId, cancellationToken);

    /// <inheritdoc />
    public Task<CatalogProductCardRecord?> GetByIdInTenantAsync(
        Guid tenantId, ProductId productId, CancellationToken cancellationToken) =>
        GetByIdCoreAsync(tenantId, productId, cancellationToken);

    private async Task<CatalogProductCardRecord?> GetByIdCoreAsync(
        Guid? tenantId, ProductId productId, CancellationToken cancellationToken)
    {
        if (productId.IsEmpty)
        {
            return null;
        }

        var route = router.ResolveReadEndpoint(tenantId);
        var timeoutSeconds = optionsMonitor.CurrentValue.CommandTimeoutSeconds;
        var started = Stopwatch.GetTimestamp();

        try
        {
            var row = await router.ExecuteReadAsync(
                route,
                async (dataSource, ct) =>
                {
                    await using var connection = await dataSource.OpenConnectionAsync(ct);

                    // CommandDefinition обязателен для проброса CancellationToken и CommandTimeout в Dapper.
                    var command = new CommandDefinition(
                        tenantId.HasValue ? CatalogReadModelSql.GetByTenantAndIdSql : CatalogReadModelSql.GetByIdSql,
                        new { product_id = productId.Value, tenant_id = tenantId },
                        commandTimeout: timeoutSeconds,
                        cancellationToken: ct);

                    return await connection.QuerySingleOrDefaultAsync<CatalogProductCardReadRow>(command);
                },
                cancellationToken);

            metrics.RecordQuery("get_by_id", route.Target, route.ShardId, "ok", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return row?.ToRecord();
        }
        catch
        {
            metrics.RecordQuery("get_by_id", route.Target, route.ShardId, "error", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<Page<CatalogProductCardRecord>> ListAsync(
        ProductCardListCriteria criteria,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        CatalogReadModelCursor? decodedCursor = null;
        if (criteria.AfterCursor is not null)
        {
            if (!CatalogReadModelCursorCodec.TryDecode(criteria.AfterCursor, criteria.Sort, out var parsed))
            {
                throw new ArgumentException("Invalid read-model pagination cursor.", nameof(criteria));
            }

            decodedCursor = parsed;
        }

        var route = router.ResolveReadEndpoint(criteria.TenantId);
        var sql = CatalogReadModelSql.BuildListSql(criteria, decodedCursor.HasValue);
        var parameters = BuildListParameters(criteria, decodedCursor);
        var timeoutSeconds = optionsMonitor.CurrentValue.CommandTimeoutSeconds;
        var started = Stopwatch.GetTimestamp();

        List<CatalogProductCardReadRow> rawRows;
        try
        {
            rawRows = await router.ExecuteReadAsync(
                route,
                async (dataSource, ct) =>
                {
                    await using var connection = await dataSource.OpenConnectionAsync(ct);
                    var command = new CommandDefinition(
                        sql,
                        parameters,
                        commandTimeout: timeoutSeconds,
                        flags: CommandFlags.Buffered,
                        cancellationToken: ct);

                    return (await connection.QueryAsync<CatalogProductCardReadRow>(command)).AsList();
                },
                cancellationToken);

            metrics.RecordQuery("list", route.Target, route.ShardId, "ok", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch
        {
            metrics.RecordQuery("list", route.Target, route.ShardId, "error", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }

        var hasMore = rawRows.Count > criteria.Limit;
        var count = hasMore ? criteria.Limit : rawRows.Count;

        if (count == 0)
        {
            return new Page<CatalogProductCardRecord>(
                Array.Empty<CatalogProductCardRecord>(),
                new PageInfo(null, null, false, decodedCursor.HasValue));
        }

        var items = new CatalogProductCardRecord[count];
        for (var index = 0; index < count; index++)
        {
            items[index] = rawRows[index].ToRecord();
        }

        var nextCursor = hasMore ? CatalogReadModelCursorCodec.Encode(criteria.Sort, items[^1]) : null;
        return new Page<CatalogProductCardRecord>(
            items,
            new PageInfo(nextCursor, null, hasMore, decodedCursor.HasValue));
    }

    private static DynamicParameters BuildListParameters(
        ProductCardListCriteria criteria,
        CatalogReadModelCursor? decodedCursor)
    {
        var parameters = new DynamicParameters();
        if (criteria.TenantId.HasValue)
        {
            parameters.Add("tenant_id", criteria.TenantId.Value, DbType.Guid);
        }

        if (criteria.Category is not null)
        {
            parameters.Add("category", criteria.Category, DbType.String);
        }

        if (criteria.MinPrice.HasValue)
        {
            parameters.Add("min_price", criteria.MinPrice.Value, DbType.Decimal);
        }

        if (criteria.MaxPrice.HasValue)
        {
            parameters.Add("max_price", criteria.MaxPrice.Value, DbType.Decimal);
        }

        if (decodedCursor is { } cursor)
        {
            parameters.Add("cursor_id", cursor.ProductId, DbType.Guid);
            switch (criteria.Sort)
            {
                case CatalogProductCardSortOption.Newest:
                    // Npgsql требует UTC DateTime для колонок PostgreSQL timestamptz.
                    parameters.Add("cursor_created_at", cursor.CreatedAtUtc!.Value.UtcDateTime, DbType.DateTime);
                    break;
                case CatalogProductCardSortOption.PriceAsc:
                case CatalogProductCardSortOption.PriceDesc:
                    parameters.Add("cursor_price", cursor.Price!.Value, DbType.Decimal);
                    break;
                case CatalogProductCardSortOption.Popular:
                    parameters.Add("cursor_sold_count", cursor.TotalSoldCount!.Value, DbType.Int64);
                    break;
            }
        }

        parameters.Add("limit", criteria.Limit + 1, DbType.Int32);
        return parameters;
    }

    /// <summary>
    /// Внутренняя плоская строка маппинга Dapper.
    /// Изолирует <see cref="CatalogProductCardRecord"/> от особенностей Npgsql (<c>timestamptz → DateTime</c> UTC)
    /// и строкового хранения <see cref="ProductStatus"/> без глобальных <c>SqlMapper.TypeHandler</c>.
    /// </summary>
    internal sealed class CatalogProductCardReadRow
    {
        public Guid ProductId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public decimal Price { get; init; }
        public string Category { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
        public DateTime CreatedAtUtc { get; init; }
        public string? ImageS3Key { get; init; }
        public DateTime? ImageUpdatedAtUtc { get; init; }
        public Guid OwnerId { get; init; }
        public string OwnerRole { get; init; } = string.Empty;
        public bool OwnerIsActive { get; init; }
        public int AvailableStock { get; init; }
        public int ReservedStock { get; init; }
        public long TotalSoldCount { get; init; }
        public DateTime? LastSoldAtUtc { get; init; }
        public int CatalogSearchRevision { get; init; }
        public long OwnerProjectionVersion { get; init; }
        public long InventoryProjectionVersion { get; init; }
        public long OrderProjectionVersion { get; init; }

        internal CatalogProductCardRecord ToRecord()
        {
            var status = Status switch
            {
                "active" => ProductStatus.Active,
                "inactive" => ProductStatus.Inactive,
                "deleted" => ProductStatus.Deleted,
                var raw => throw new InvalidDataException($"Unknown read-model product status '{raw}'.")
            };

            return new CatalogProductCardRecord(
                ProductId: ProductId,
                Name: Name,
                Description: Description,
                Price: Price,
                Category: Category,
                Status: status,
                CreatedAtUtc: ToUtcOffset(CreatedAtUtc),
                ImageS3Key: ImageS3Key,
                ImageUpdatedAtUtc: ImageUpdatedAtUtc.HasValue ? ToUtcOffset(ImageUpdatedAtUtc.Value) : null,
                OwnerId: OwnerId,
                OwnerRole: OwnerRole,
                OwnerIsActive: OwnerIsActive,
                AvailableStock: AvailableStock,
                ReservedStock: ReservedStock,
                TotalSoldCount: TotalSoldCount,
                LastSoldAtUtc: LastSoldAtUtc.HasValue ? ToUtcOffset(LastSoldAtUtc.Value) : null,
                CatalogSearchRevision: CatalogSearchRevision,
                OwnerProjectionVersion: OwnerProjectionVersion,
                InventoryProjectionVersion: InventoryProjectionVersion,
                OrderProjectionVersion: OrderProjectionVersion);
        }

        private static DateTimeOffset ToUtcOffset(DateTime value)
        {
            var utc = value.Kind == DateTimeKind.Utc
                ? value
                : DateTime.SpecifyKind(value, DateTimeKind.Utc);
            return new DateTimeOffset(utc);
        }
    }
}
