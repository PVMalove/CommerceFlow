using Microsoft.EntityFrameworkCore;

namespace ProductsFlow.Persistence.SqlServer.EntityFramework;

/// <summary>
/// Выполняет составные операции в активной транзакции MS SQL Server с точкой сохранения (<c>SAVE TRANSACTION</c>),
/// позволяя откатывать локальную ошибку уникальности без разрушения внешней транзакции.
/// </summary>
public static class SqlServerAtomic
{
    /// <summary>
    /// Оборачивает операцию в точку сохранения (<c>savepoint</c>) активной транзакции MS SQL Server.
    /// </summary>
    /// <typeparam name="T">Тип возвращаемого результата.</typeparam>
    /// <param name="context">Контекст EF Core с активной транзакцией.</param>
    /// <param name="work">Асинхронная операция в рамках точки сохранения.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Результат выполнения операции.</returns>
    public static async Task<T> ExecuteAsync<T>(
        DbContext context,
        Func<Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);

        var transaction = context.Database.CurrentTransaction
                          ?? throw new InvalidOperationException(
                              "SqlServerAtomic requires an active database transaction.");

        // SQL Server допускает до 32 символов в имени savepoint.
        var savepointName = Guid.NewGuid().ToString("N");
        await transaction.CreateSavepointAsync(savepointName, cancellationToken);
        try
        {
            return await work();
        }
        catch
        {
            await transaction.RollbackToSavepointAsync(savepointName, CancellationToken.None);
            throw;
        }
    }
}
