using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ProductsFlow.Persistence.SqlServer.EntityFramework;

/// <summary>
/// Классифицирует коды ошибок MS SQL Server (<c>2601</c>, <c>2627</c>, <c>1205</c>) для идемпотентной обработки
/// конфликтов уникальности и повторов при сбоях.
/// </summary>
public static class SqlServerErrorHelper
{
    /// <summary>
    /// Нарушение уникального индекса (<c>Cannot insert duplicate key row in object with unique index</c>).
    /// </summary>
    public const int DuplicateKeyRow = 2601;

    /// <summary>
    /// Нарушение ограничения <c>PRIMARY KEY</c> или <c>UNIQUE CONSTRAINT</c>.
    /// </summary>
    public const int UniqueConstraintViolation = 2627;

    /// <summary>
    /// Взаимоблокировка (deadlock victim) в MS SQL Server.
    /// </summary>
    public const int DeadlockVictim = 1205;

    /// <summary>
    /// Проверяет, вызвано ли исключение <see cref="DbUpdateException"/> нарушением уникальности в MS SQL Server
    /// (коды <c>2601</c> или <c>2627</c>), опционально уточняя имя индекса или ограничения.
    /// </summary>
    /// <param name="exception">Исключение EF Core при сохранении изменений.</param>
    /// <param name="constraintOrIndexName">Опциональное имя ограничения или индекса для точного сопоставления.</param>
    /// <returns><c>true</c>, если ошибка соответствует ожидаемому нарушению уникальности.</returns>
    public static bool IsUniqueViolation(DbUpdateException exception, string? constraintOrIndexName = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return FindSqlException(exception) is { } sqlException
               && IsUniqueViolation(sqlException, constraintOrIndexName);
    }

    /// <summary>
    /// Проверяет, соответствует ли <see cref="SqlException"/> нарушению уникальности (<c>2601</c> или <c>2627</c>).
    /// </summary>
    /// <param name="exception">Исключение драйвера <c>Microsoft.Data.SqlClient</c>.</param>
    /// <param name="constraintOrIndexName">Опциональное имя ограничения или индекса.</param>
    /// <returns><c>true</c>, если ошибка соответствует нарушению уникальности.</returns>
    public static bool IsUniqueViolation(SqlException exception, string? constraintOrIndexName = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception.Number is not (DuplicateKeyRow or UniqueConstraintViolation))
        {
            return false;
        }

        return string.IsNullOrEmpty(constraintOrIndexName)
               || exception.Message.Contains(constraintOrIndexName, StringComparison.OrdinalIgnoreCase);
    }

    private static SqlException? FindSqlException(Exception exception)
    {
        Exception? current = exception;
        while (current is not null)
        {
            if (current is SqlException sqlException)
            {
                return sqlException;
            }

            current = current.InnerException;
        }

        return null;
    }
}
