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
    TimeProvider clock) : ICatalogUnitOfWorkFactory
{
    /// <inheritdoc />
    public async Task<ICatalogUnitOfWork> BeginAsync(
        Guid? actorUserId = null,
        string? traceContext = null,
        CancellationToken cancellationToken = default)
    {
        var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        try
        {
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

            return new SqlServerCatalogUnitOfWork(context, transaction, products, owners, audit, identityEvents);
        }
        catch
        {
            await context.DisposeAsync();
            throw;
        }
    }
}
