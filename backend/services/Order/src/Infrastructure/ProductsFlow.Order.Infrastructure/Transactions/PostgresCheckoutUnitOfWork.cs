using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Infrastructure.Persistence;
using ProductsFlow.Order.Infrastructure.Repositories;

namespace ProductsFlow.Order.Infrastructure.Transactions;

/// <summary>
/// Граница атомарного сохранения репозиториев сервиса; освобождение без фиксации отменяет изменения.
/// </summary>
public sealed class PostgresCheckoutUnitOfWork : ICheckoutUnitOfWork, IOrderCancellationUnitOfWork
{
    private readonly IAsyncDisposable owner;
    private readonly IDbContextTransaction transaction;

    internal PostgresCheckoutUnitOfWork(
        IAsyncDisposable owner,
        IDbContextTransaction transaction,
        ICartRepository carts,
        IOrderRepository orders,
        IIdempotencyKeyRepository idempotencyKeys,
        ISagaCommandOutboxRepository sagaCommandOutbox,
        PostgresProcessedMessageRepository processedMessages)
    {
        this.owner = owner;
        this.transaction = transaction;
        Carts = carts;
        Orders = orders;
        IdempotencyKeys = idempotencyKeys;
        SagaCommandOutbox = sagaCommandOutbox;
        ProcessedMessages = processedMessages;
    }

    /// <summary>
    /// Репозиторий корзин в текущей транзакции.
    /// </summary>
    public ICartRepository Carts
    {
        get;
    }

    /// <summary>
    /// Репозиторий заказов в текущей транзакции.
    /// </summary>
    public IOrderRepository Orders
    {
        get;
    }

    /// <summary>
    /// Записи ключей оформления в текущей транзакции.
    /// </summary>
    public IIdempotencyKeyRepository IdempotencyKeys
    {
        get;
    }

    /// <summary>
    /// Очередь исходящих команд саги в текущей транзакции.
    /// </summary>
    public ISagaCommandOutboxRepository SagaCommandOutbox
    {
        get;
    }

    /// <summary>
    /// Дедупликация входящих событий в текущей транзакции.
    /// </summary>
    public PostgresProcessedMessageRepository ProcessedMessages
    {
        get;
    }

    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="source">Пул подключений PostgreSQL, принадлежащий вызывающей стороне.</param>
    /// <param name="traceContext">Контекст трассировки; <c>null</c> означает его отсутствие.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    public static Task<PostgresCheckoutUnitOfWork> BeginAsync(NpgsqlDataSource source, string? traceContext = null,
        CancellationToken cancellationToken = default)
    {
        var options = new DbContextOptionsBuilder<OrderDbContext>().UseNpgsql(source).Options;
        return BeginAsync(new OrderDbContext(options), traceContext, cancellationToken);
    }

    internal static async Task<PostgresCheckoutUnitOfWork> BeginAsync(OrderDbContext context, string? traceContext,
        CancellationToken cancellationToken)
    {
        try
        {
            var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            var connection = (NpgsqlConnection)context.Database.GetDbConnection();
            var postgresTransaction = (NpgsqlTransaction)transaction.GetDbTransaction();
            return new PostgresCheckoutUnitOfWork(context, transaction,
                new PostgresCartRepository(context), new PostgresOrderRepository(context, traceContext),
                new PostgresIdempotencyKeyRepository(context), new PostgresSagaCommandOutboxRepository(context),
                new PostgresProcessedMessageRepository(connection, postgresTransaction));
        }
        catch
        {
            await context.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Фиксирует изменения текущей транзакции.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task CommitAsync(CancellationToken cancellationToken = default) =>
        transaction.CommitAsync(cancellationToken);

    /// <summary>
    /// Отменяет изменения текущей транзакции.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task RollbackAsync(CancellationToken cancellationToken = default) =>
        transaction.RollbackAsync(cancellationToken);

    /// <summary>
    /// Освобождает принадлежащие экземпляру ресурсы.
    /// </summary>
    /// <returns>Задача <see cref="ValueTask"/>, которая завершается после выполнения операции.</returns>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await transaction.DisposeAsync();
        }
        finally
        {
            await owner.DisposeAsync();
        }
    }
}
