using System.Diagnostics;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Catalog.ReadModel.Postgres.Routing;
using ProductsFlow.Catalog.ReadModel.Postgres.Schema;

namespace ProductsFlow.Catalog.ReadModel.Postgres;

/// <summary>
/// Атомарный проектор событий из <c>Catalog</c>, <c>Identity</c>, <c>Inventory</c> и <c>Order</c>
/// в primary-узлы PostgreSQL Read-Model (<c>catalog_product_cards</c>) поверх <see cref="ICatalogReadModelShardRouter"/>.
/// Товарные события маршрутизируются на primary целевого tenant-шарда; глобальные события <c>Identity</c>
/// доставляются на все активные шарды с независимыми монотонными версиями.
/// </summary>
public sealed class PostgresCatalogProductCardProjector(
    ICatalogReadModelShardRouter router,
    IOptionsMonitor<CatalogReadModelPostgresOptions> optionsMonitor,
    CatalogReadModelMetrics metrics) : ICatalogProductCardProjector
{
    /// <inheritdoc />
    public async Task<bool> UpsertCatalogSnapshotAsync(
        ProductState snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var status = snapshot.Status switch
        {
            ProductStatus.Active => "active",
            ProductStatus.Inactive => "inactive",
            ProductStatus.Deleted => "deleted",
            _ => throw new ArgumentOutOfRangeException(nameof(snapshot))
        };

        var (shardId, dataSource) = router.ResolveWriteEndpoint(snapshot.TenantId);
        var started = Stopwatch.GetTimestamp();
        try
        {
            await using var command = dataSource.CreateCommand(CatalogReadModelSql.UpsertCatalogSnapshotSql);
            command.CommandTimeout = optionsMonitor.CurrentValue.CommandTimeoutSeconds;
            command.Parameters.Add(new NpgsqlParameter("@product_id", NpgsqlDbType.Uuid) { Value = snapshot.Id.Value });
            AddTenantParameter(command, snapshot.TenantId);
            command.Parameters.Add(new NpgsqlParameter("@name", NpgsqlDbType.Varchar) { Value = snapshot.Name.Value });
            command.Parameters.Add(new NpgsqlParameter("@description", NpgsqlDbType.Text) { Value = snapshot.Description });
            command.Parameters.Add(new NpgsqlParameter("@price", NpgsqlDbType.Numeric) { Value = snapshot.Price.Value });
            command.Parameters.Add(new NpgsqlParameter("@category", NpgsqlDbType.Varchar)
                { Value = snapshot.Category.Value });
            command.Parameters.Add(new NpgsqlParameter("@status", NpgsqlDbType.Varchar) { Value = status });
            command.Parameters.Add(new NpgsqlParameter("@created_at_utc", NpgsqlDbType.TimestampTz)
            {
                Value = snapshot.CreatedAtUtc.ToUniversalTime()
            });
            command.Parameters.Add(new NpgsqlParameter("@owner_id", NpgsqlDbType.Uuid) { Value = snapshot.OwnerId.Value });
            command.Parameters.Add(new NpgsqlParameter("@search_revision", NpgsqlDbType.Integer)
            {
                Value = snapshot.SearchRevision.Value
            });

            var affected = await command.ExecuteNonQueryAsync(cancellationToken) == 1;
            metrics.RecordQuery("upsert_snapshot", "primary", shardId, "ok", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return affected;
        }
        catch
        {
            metrics.RecordQuery("upsert_snapshot", "primary", shardId, "error", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
    }

    /// <inheritdoc />
    public Task<bool> MarkDeletedAsync(
        ProductId productId, SearchRevision searchRevision, CancellationToken cancellationToken = default) =>
        MarkDeletedCoreAsync(null, productId, searchRevision, cancellationToken);

    /// <inheritdoc />
    public Task<bool> MarkDeletedInTenantAsync(
        Guid tenantId, ProductId productId, SearchRevision searchRevision, CancellationToken cancellationToken) =>
        MarkDeletedCoreAsync(tenantId, productId, searchRevision, cancellationToken);

    private async Task<bool> MarkDeletedCoreAsync(
        Guid? tenantId, ProductId productId, SearchRevision searchRevision, CancellationToken cancellationToken)
    {
        var (shardId, dataSource) = router.ResolveWriteEndpoint(tenantId);
        var started = Stopwatch.GetTimestamp();
        try
        {
            await using var command = dataSource.CreateCommand(CatalogReadModelSql.MarkDeletedSql);
            AddTenantParameter(command, tenantId);
            command.CommandTimeout = optionsMonitor.CurrentValue.CommandTimeoutSeconds;
            command.Parameters.Add(new NpgsqlParameter("@product_id", NpgsqlDbType.Uuid) { Value = productId.Value });
            command.Parameters.Add(new NpgsqlParameter("@search_revision", NpgsqlDbType.Integer)
            {
                Value = searchRevision.Value
            });

            var affected = await command.ExecuteNonQueryAsync(cancellationToken) == 1;
            metrics.RecordQuery("mark_deleted", "primary", shardId, "ok", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return affected;
        }
        catch
        {
            metrics.RecordQuery("mark_deleted", "primary", shardId, "error", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
    }

    /// <inheritdoc />
    public Task ApplyImageMetadataAsync(
        ProductId productId, string? imageS3Key, DateTimeOffset? imageUpdatedAtUtc,
        CancellationToken cancellationToken = default) =>
        ApplyImageMetadataCoreAsync(null, productId, imageS3Key, imageUpdatedAtUtc, cancellationToken);

    /// <inheritdoc />
    public Task ApplyImageMetadataInTenantAsync(
        Guid tenantId, ProductId productId, string? imageS3Key, DateTimeOffset? imageUpdatedAtUtc,
        CancellationToken cancellationToken) =>
        ApplyImageMetadataCoreAsync(tenantId, productId, imageS3Key, imageUpdatedAtUtc, cancellationToken);

    private async Task ApplyImageMetadataCoreAsync(
        Guid? tenantId,
        ProductId productId,
        string? imageS3Key,
        DateTimeOffset? imageUpdatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        var (shardId, dataSource) = router.ResolveWriteEndpoint(tenantId);
        var started = Stopwatch.GetTimestamp();
        try
        {
            await using var command = dataSource.CreateCommand(CatalogReadModelSql.ApplyImageMetadataSql);
            AddTenantParameter(command, tenantId);
            command.CommandTimeout = optionsMonitor.CurrentValue.CommandTimeoutSeconds;
            command.Parameters.Add(new NpgsqlParameter("@product_id", NpgsqlDbType.Uuid) { Value = productId.Value });
            command.Parameters.Add(new NpgsqlParameter("@image_s3_key", NpgsqlDbType.Varchar)
            {
                Value = (object?)imageS3Key ?? DBNull.Value
            });
            command.Parameters.Add(new NpgsqlParameter("@image_updated_at_utc", NpgsqlDbType.TimestampTz)
            {
                Value = imageUpdatedAtUtc.HasValue ? imageUpdatedAtUtc.Value.ToUniversalTime() : DBNull.Value
            });

            await command.ExecuteNonQueryAsync(cancellationToken);
            metrics.RecordQuery("apply_image", "primary", shardId, "ok", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch
        {
            metrics.RecordQuery("apply_image", "primary", shardId, "error", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
    }

    private static void AddTenantParameter(NpgsqlCommand command, Guid? tenantId) =>
        command.Parameters.Add(new NpgsqlParameter("@tenant_id", NpgsqlDbType.Uuid)
        {
            Value = (object?)tenantId ?? DBNull.Value
        });

    /// <inheritdoc />
    public async Task<int> ApplyOwnerStateAsync(
        OwnerId ownerId,
        string? role,
        bool? isActive,
        long outboxVersion,
        CancellationToken cancellationToken = default)
    {
        // Владелец может встречаться в нескольких tenant — глобальные события Identity применяются на всех активных шардах.
        var totalAffected = 0;
        var allShards = router.GetAllPrimaryShards();
        for (var i = 0; i < allShards.Count; i++)
        {
            var (shardId, dataSource) = allShards[i];
            var started = Stopwatch.GetTimestamp();
            try
            {
                await using var command = dataSource.CreateCommand(CatalogReadModelSql.ApplyOwnerStateSql);
                command.CommandTimeout = optionsMonitor.CurrentValue.CommandTimeoutSeconds;
                command.Parameters.Add(new NpgsqlParameter("@owner_id", NpgsqlDbType.Uuid) { Value = ownerId.Value });
                command.Parameters.Add(new NpgsqlParameter("@owner_role", NpgsqlDbType.Varchar)
                {
                    Value = (object?)role ?? DBNull.Value
                });
                command.Parameters.Add(new NpgsqlParameter("@owner_is_active", NpgsqlDbType.Boolean)
                {
                    Value = isActive.HasValue ? isActive.Value : DBNull.Value
                });
                command.Parameters.Add(new NpgsqlParameter("@outbox_version", NpgsqlDbType.Bigint) { Value = outboxVersion });

                totalAffected += await command.ExecuteNonQueryAsync(cancellationToken);
                metrics.RecordQuery("apply_owner", "primary", shardId, "ok", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            catch
            {
                metrics.RecordQuery("apply_owner", "primary", shardId, "error", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                throw;
            }
        }

        return totalAffected;
    }

    /// <inheritdoc />
    public async Task<bool> ApplyInventoryStockAsync(
        ProductId productId,
        int availableStock,
        int reservedStock,
        long inventoryVersion,
        CancellationToken cancellationToken = default)
    {
        // События Inventory без tenant маршрутизируются строго в legacy-шард (спецификация §5.2).
        var (shardId, dataSource) = router.ResolveWriteEndpoint(null);
        var started = Stopwatch.GetTimestamp();
        try
        {
            await using var command = dataSource.CreateCommand(CatalogReadModelSql.ApplyInventoryStockSql);
            command.CommandTimeout = optionsMonitor.CurrentValue.CommandTimeoutSeconds;
            command.Parameters.Add(new NpgsqlParameter("@product_id", NpgsqlDbType.Uuid) { Value = productId.Value });
            command.Parameters.Add(new NpgsqlParameter("@available_stock", NpgsqlDbType.Integer)
                { Value = availableStock });
            command.Parameters.Add(new NpgsqlParameter("@reserved_stock", NpgsqlDbType.Integer) { Value = reservedStock });
            command.Parameters.Add(new NpgsqlParameter("@inventory_version", NpgsqlDbType.Bigint)
                { Value = inventoryVersion });

            var affected = await command.ExecuteNonQueryAsync(cancellationToken) == 1;
            metrics.RecordQuery("apply_inventory", "primary", shardId, "ok", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return affected;
        }
        catch
        {
            metrics.RecordQuery("apply_inventory", "primary", shardId, "error", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<bool> ApplyOrderCompletedAsync(
        ProductId productId,
        int soldDelta,
        DateTimeOffset soldAtUtc,
        long orderEventVersion,
        CancellationToken cancellationToken = default)
    {
        // События Order без tenant маршрутизируются строго в legacy-шард (спецификация §5.2).
        var (shardId, dataSource) = router.ResolveWriteEndpoint(null);
        var started = Stopwatch.GetTimestamp();
        try
        {
            await using var command = dataSource.CreateCommand(CatalogReadModelSql.ApplyOrderCompletedSql);
            command.CommandTimeout = optionsMonitor.CurrentValue.CommandTimeoutSeconds;
            command.Parameters.Add(new NpgsqlParameter("@product_id", NpgsqlDbType.Uuid) { Value = productId.Value });
            command.Parameters.Add(new NpgsqlParameter("@sold_delta", NpgsqlDbType.Bigint) { Value = (long)soldDelta });
            command.Parameters.Add(new NpgsqlParameter("@sold_at_utc", NpgsqlDbType.TimestampTz)
            {
                Value = soldAtUtc.ToUniversalTime()
            });
            command.Parameters.Add(new NpgsqlParameter("@order_version", NpgsqlDbType.Bigint)
                { Value = orderEventVersion });

            var affected = await command.ExecuteNonQueryAsync(cancellationToken) == 1;
            metrics.RecordQuery("apply_order", "primary", shardId, "ok", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return affected;
        }
        catch
        {
            metrics.RecordQuery("apply_order", "primary", shardId, "error", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
    }
}
