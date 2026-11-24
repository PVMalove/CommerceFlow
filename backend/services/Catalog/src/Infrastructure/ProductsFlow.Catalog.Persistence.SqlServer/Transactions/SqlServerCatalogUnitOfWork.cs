using Microsoft.EntityFrameworkCore.Storage;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;

namespace ProductsFlow.Catalog.Persistence.SqlServer.Transactions;

/// <summary>
/// Единица работы MS SQL Server, объединяющая репозитории Catalog над одним пулируемым <see cref="CatalogSqlServerDbContext"/>
/// и одной явной транзакцией <see cref="IDbContextTransaction"/>.
/// </summary>
public sealed class SqlServerCatalogUnitOfWork(
    CatalogSqlServerDbContext context,
    IDbContextTransaction transaction,
    IProductRepository products,
    IOwnerReadModel owners,
    IProductAuditReader audit,
    IProcessedIdentityEventRepository identityEvents) : ICatalogUnitOfWork
{
    private bool completed;

    /// <inheritdoc />
    public IProductRepository Products => products;

    /// <inheritdoc />
    public IOwnerReadModel Owners => owners;

    /// <inheritdoc />
    public IProductAuditReader Audit => audit;

    /// <inheritdoc />
    public IProcessedIdentityEventRepository IdentityEvents => identityEvents;

    /// <inheritdoc />
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await transaction.CommitAsync(cancellationToken);
        this.completed = true;
    }

    /// <inheritdoc />
    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (!this.completed)
        {
            await transaction.RollbackAsync(cancellationToken);
            this.completed = true;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await transaction.DisposeAsync();
        await context.DisposeAsync();
    }
}
