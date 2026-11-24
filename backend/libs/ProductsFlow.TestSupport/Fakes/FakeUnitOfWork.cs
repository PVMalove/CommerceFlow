using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.TestSupport.Fakes;

/// <summary>
/// Тестовая транзакция, отменяемая при освобождении без фиксации.
/// </summary>
public class FakeUnitOfWork : IUnitOfWork
{
    /// <summary>
    /// Признак фиксации тестовой транзакции.
    /// </summary>
    public bool Committed
    {
        get;
        private set;
    }

    /// <summary>
    /// Признак отмены тестовой транзакции.
    /// </summary>
    public bool RolledBack
    {
        get;
        private set;
    }

    /// <summary>
    /// Отмечает тестовую транзакцию зафиксированной.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task CommitAsync(CancellationToken cancellationToken = default)
    {
        Committed = true;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Отмечает тестовую транзакцию отменённой.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        RolledBack = true;
        Committed = false;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Отмечает тестовую транзакцию отменённой, если фиксация не выполнялась.
    /// </summary>
    /// <returns>Задача <see cref="ValueTask"/>, которая завершается после выполнения операции.</returns>
    public async ValueTask DisposeAsync()
    {
        if (!Committed)
        {
            await RollbackAsync();
        }
    }
}
