using Microsoft.EntityFrameworkCore;

namespace ProductsFlow.Persistence.SqlServer.EntityFramework;

/// <summary>
/// Выполняет идемпотентную вставку сущности в MS SQL Server с безопасным откатом к savepoint
/// при нарушении первичного ключа или уникального индекса (<c>2601</c>/<c>2627</c>).
/// </summary>
public static class SqlServerInsert
{
    /// <summary>
    /// Пытается вставить новую запись в рамках активной транзакции, возвращая <c>false</c> при дубликате ключа.
    /// </summary>
    /// <typeparam name="TEntity">Тип EF-сущности.</typeparam>
    /// <param name="context">Контекст EF Core с активной транзакцией.</param>
    /// <param name="entity">Вставляемая сущность.</param>
    /// <param name="constraintOrIndexName">Имя первичного ключа или уникального индекса.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>true</c>, если строка вставлена; <c>false</c>, если строка с таким ключом уже существует.</returns>
    public static async Task<bool> TryAddAsync<TEntity>(
        DbContext context,
        TEntity entity,
        string constraintOrIndexName,
        CancellationToken cancellationToken = default)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entity);

        try
        {
            return await SqlServerAtomic.ExecuteAsync(
                context,
                async () =>
                {
                    context.Set<TEntity>().Add(entity);
                    await context.SaveChangesAsync(cancellationToken);
                    return true;
                },
                cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlServerErrorHelper.IsUniqueViolation(exception,
                                                      constraintOrIndexName))
        {
            context.Entry(entity).State = EntityState.Detached;
            return false;
        }
    }
}
