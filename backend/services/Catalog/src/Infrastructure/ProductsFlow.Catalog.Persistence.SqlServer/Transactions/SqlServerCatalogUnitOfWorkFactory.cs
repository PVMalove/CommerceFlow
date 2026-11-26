using System.Data;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Persistence.SqlServer.EventSourcing;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;
using ProductsFlow.Catalog.Persistence.SqlServer.Repositories;
using ProductsFlow.Persistence.SqlServer.EventSourcing;
using ProductsFlow.Persistence.SqlServer.Outbox;

namespace ProductsFlow.Catalog.Persistence.SqlServer.Transactions;

/// <summary>
/// Фабрика изолированных транзакций MS SQL Server на базе пулируемого <see cref="IDbContextFactory{TContext}"/>
/// (<c>AddPooledDbContextFactory</c> снижает давление на Gen 0, возвращая <see cref="CatalogSqlServerDbContext"/> в пул).
/// </summary>
public sealed class SqlServerCatalogUnitOfWorkFactory(
    IDbContextFactory<CatalogSqlServerDbContext> contextFactory,
    ICatalogCursorCodec cursorCodec,
    SqlServerProductEventCodec eventCodec,
    TimeProvider clock) : ICatalogUnitOfWorkFactory, ICatalogTenantStore
{
    /// <inheritdoc />
    public Task<ICatalogUnitOfWork> BeginAsync(
        Guid? actorUserId = null, string? traceContext = null, CancellationToken cancellationToken = default) =>
        BeginCoreAsync(null, actorUserId, traceContext, cancellationToken);

    /// <inheritdoc />
    public Task<ICatalogUnitOfWork> BeginTenantAsync(
        Guid tenantId, Guid? actorUserId, string? traceContext, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty)
        {
            throw new CatalogTenantAccessDeniedException();
        }

        return BeginCoreAsync(tenantId, actorUserId, traceContext, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> IsMemberAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.TenantMemberships.AnyAsync(
            row => row.TenantId == tenantId && row.UserId == userId, cancellationToken);
    }

    private async Task<ICatalogUnitOfWork> BeginCoreAsync(
        Guid? tenantId, Guid? actorUserId, string? traceContext, CancellationToken cancellationToken)
    {
        var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        try
        {
            context.RequestTenantId = tenantId;
            var transaction = await context.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);
            var operation = new SqlServerCatalogOperationContext
            {
                ActorUserId = actorUserId,
                TraceContext = traceContext
            };
            var eventStore = new SqlServerEventStore<CatalogSqlServerDbContext>(context);
            var outbox = new SqlServerTransactionalEventOutbox<CatalogSqlServerDbContext>(context);
            var listQuery = new SqlServerProductListQuery(context, cursorCodec);
            var products = new SqlServerProductRepository(
                context,
                operation,
                listQuery,
                clock,
                eventStore,
                eventCodec,
                outbox);
            var owners = new SqlServerOwnerReadModel(context);
            var audit = new SqlServerProductAuditReader(context);
            var identityEvents = new SqlServerProcessedIdentityEventRepository(context, clock);

            if (tenantId is { } tenant && actorUserId is { } actor
                                       && await context.TenantMemberships.FromSqlInterpolated($"""
                                            SELECT tenant_id, user_id FROM dbo.catalog_tenant_memberships WITH (UPDLOCK, ROWLOCK)
                                            WHERE tenant_id = {tenant} AND user_id = {actor}
                                            """).AsNoTracking().SingleOrDefaultAsync(cancellationToken) is null)
            {
                throw new CatalogTenantAccessDeniedException();
            }

            return new SqlServerCatalogUnitOfWork(context, transaction, products, owners, audit, identityEvents,
                outbox, traceContext);
        }
        catch
        {
            await context.DisposeAsync();
            throw;
        }
    }
}
