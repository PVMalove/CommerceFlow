using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Infrastructure.Persistence;

namespace ProductsFlow.Inventory.Infrastructure.Transactions;

/// <summary>
/// Создаёт транзакционные области Inventory и присоединяет обработчики к транзакции транспортного inbox.
/// </summary>
public sealed class PostgresInventoryUnitOfWorkFactory : IInventoryUnitOfWorkFactory
{
    private readonly IServiceScopeFactory scopeFactory;

    /// <summary>
    /// Принимает фабрику областей контейнера сервиса.
    /// </summary>
    /// <param name="scopeFactory">Фабрика независимых scoped-контекстов и репозиториев.</param>
    public PostgresInventoryUnitOfWorkFactory(IServiceScopeFactory scopeFactory)
    {
        this.scopeFactory = scopeFactory;
    }

    /// <inheritdoc />
    public async Task<IInventoryUnitOfWork> BeginAsync(
        CancellationToken cancellationToken = default,
        string? actorId = null,
        string? traceContext = null)
    {
        var scope = this.scopeFactory.CreateAsyncScope();

        try
        {
            ConfigureOperation(scope.ServiceProvider, actorId, traceContext);

            var context = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

            return ActivatorUtilities.CreateInstance<PostgresInventoryUnitOfWork>(
                scope.ServiceProvider, (IAsyncDisposable)scope, transaction, true);
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Присоединяет DI-область к уже открытой транзакции inbox, не передавая ей владение подключением.
    /// </summary>
    /// <param name="connection">Открытое подключение PostgreSQL внешнего обработчика.</param>
    /// <param name="transaction">Транзакция на <paramref name="connection"/>; commit остаётся у вызывающего.</param>
    /// <param name="cancellationToken">Токен отмены присоединения.</param>
    /// <param name="actorId">Проверенный инициатор либо <c>null</c>.</param>
    /// <param name="traceContext">Разрешённый контекст трассировки либо <c>null</c>.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит область репозиториев без права commit/rollback внешней транзакции.</returns>
    /// <exception cref="ArgumentException">Транзакция не принадлежит переданному подключению.</exception>
    /// <exception cref="ArgumentNullException">Подключение или транзакция равны <c>null</c>.</exception>
    public async Task<IInventoryUnitOfWork> AttachAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken = default,
        string? actorId = null,
        string? traceContext = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);

        if (!ReferenceEquals(transaction.Connection, connection))
        {
            throw new ArgumentException("The transaction must belong to the supplied connection.", nameof(transaction));
        }

        var scope = this.scopeFactory.CreateAsyncScope();

        try
        {
            ConfigureOperation(scope.ServiceProvider, actorId, traceContext);

            var context = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            context.Database.SetDbConnection(connection, contextOwnsConnection: false);

            var attached = await context.Database.UseTransactionAsync(transaction, cancellationToken);

            return ActivatorUtilities.CreateInstance<PostgresInventoryUnitOfWork>(
                scope.ServiceProvider, (IAsyncDisposable)scope, attached!, false);
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    private void ConfigureOperation(IServiceProvider services, string? actorId, string? traceContext)
    {
        var operation = services.GetRequiredService<InventoryOperationContext>();
        operation.ActorId = actorId;
        operation.TraceContext = traceContext;
    }
}
