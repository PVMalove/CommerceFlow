using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ProductsFlow.Persistence.Postgres.EntityFramework;

/// <summary>
/// Обрабатывает только ожидаемый конфликт уникальности через savepoint EF Core, не отравляя внешнюю транзакцию.
/// </summary>
public static class PostgresInsert
{
    /// <summary>
    /// Пытается вставить запись; конфликт другого ограничения распространяется вызывающей стороне.
    /// </summary>
    /// <typeparam name="TEntity">Тип сопоставленной сущности EF Core.</typeparam>
    /// <param name="context">Контекст без посторонних ожидающих изменений.</param>
    /// <param name="entity">Новая запись.</param>
    /// <param name="constraintName">Имя ожидаемого ограничения уникальности.</param>
    /// <param name="cancellationToken">Токен отмены сохранения.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — <c>true</c> после вставки; <c>false</c> при ожидаемом дубликате.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция или автоматические savepoint отсутствуют.</exception>
    public static async Task<bool> TryAddAsync<TEntity>(DbContext context, TEntity entity, string constraintName,
        CancellationToken cancellationToken = default)
        where TEntity : class
    {
        if (context.Database.CurrentTransaction is null || !context.Database.AutoSavepointsEnabled)
        {
            throw new InvalidOperationException(
                "Duplicate-safe insertion requires an active transaction and EF savepoints.");
        }

        var entry = context.Add(entity);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception)when (exception.InnerException is PostgresException
                                                 {
                                                     SqlState: PostgresErrorCodes.UniqueViolation
                                                 } postgres && postgres.ConstraintName == constraintName)
        {
            return false;
        }
        finally
        {
            entry.State = EntityState.Detached;
        }
    }
}
