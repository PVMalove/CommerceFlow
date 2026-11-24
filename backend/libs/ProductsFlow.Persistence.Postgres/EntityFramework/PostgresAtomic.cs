using Microsoft.EntityFrameworkCore;

namespace ProductsFlow.Persistence.Postgres.EntityFramework;

/// <summary>
/// Ограничивает составную операцию savepoint, сохраняя пригодность внешней транзакции при ошибке.
/// </summary>
public static class PostgresAtomic
{
    /// <summary>
    /// Выполняет составное сохранение и отменяет все его записи при исключении.
    /// </summary>
    /// <typeparam name="T">Тип результата операции.</typeparam>
    /// <param name="context">Контекст с активной транзакцией.</param>
    /// <param name="operation">Операция над общей транзакцией.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — результат успешной операции.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует.</exception>
    public static async Task<T> ExecuteAsync<T>(DbContext context, Func<Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        var transaction = context.Database.CurrentTransaction ??
                          throw new InvalidOperationException("An active transaction is required.");
        var savepoint = "operation_" + Guid.NewGuid().ToString("N");
        await transaction.CreateSavepointAsync(savepoint, cancellationToken);
        try
        {
            var result = await operation();
            await transaction.ReleaseSavepointAsync(savepoint, cancellationToken);
            return result;
        }
        catch
        {
            await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            throw;
        }
    }
}
