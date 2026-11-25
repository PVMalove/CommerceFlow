using Npgsql;
using ProductsFlow.Identity.Domain.Repositories;
using ProductsFlow.Identity.Domain.UnitOfWork;
using ProductsFlow.Identity.Infrastructure.Repositories;

namespace ProductsFlow.Identity.Infrastructure.Transactions;

/// <summary>
/// Граница атомарного сохранения репозиториев сервиса; освобождение без фиксации отменяет изменения.
/// </summary>
public sealed class PostgresIdentityUnitOfWork : IIdentityUnitOfWork
{
    private readonly NpgsqlConnection connection;
    private readonly NpgsqlTransaction transaction;

    private PostgresIdentityUnitOfWork(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid? actorId,
        string? traceContext)
    {
        this.connection = connection;
        this.transaction = transaction;
        Users = new PostgresUserRepository(connection, transaction, actorId, traceContext);
    }

    /// <summary>
    /// Репозиторий пользователей в текущей транзакции.
    /// </summary>
    public IUserRepository Users
    {
        get;
    }

    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="source">Пул подключений PostgreSQL, принадлежащий вызывающей стороне.</param>
    /// <param name="actorId">Идентификатор участника, от имени которого изменяются данные; <c>null</c> означает отсутствие значения.</param>
    /// <param name="traceContext">Контекст трассировки; <c>null</c> означает его отсутствие.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    public static async Task<PostgresIdentityUnitOfWork> BeginAsync(NpgsqlDataSource source, Guid? actorId = null,
        string? traceContext = null, CancellationToken cancellationToken = default)
    {
        var connection = await source.OpenConnectionAsync(cancellationToken);
        try
        {
            return new(connection, await connection.BeginTransactionAsync(cancellationToken), actorId, traceContext);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    // The caller holds the user row lock. null means the phase was already recorded or the lease was lost.
    internal async Task<bool?> RecordDeactivationPhaseAsync(Guid userId, Guid operationId, Guid? keycloakLease,
        CancellationToken cancellationToken)
    {
        var sql = keycloakLease.HasValue
            ? """
              UPDATE identity_deactivation_operations
              SET keycloak_revoked_at = greatest(requested_at, statement_timestamp()),
                  keycloak_lease_id = NULL, keycloak_next_attempt_at = NULL, keycloak_failure = NULL
              WHERE id = @id AND user_id = @user_id AND completed_at IS NULL AND keycloak_revoked_at IS NULL
                AND keycloak_lease_id = @lease
              RETURNING catalog_committed_at IS NOT NULL
              """
            : """
              UPDATE identity_deactivation_operations
              SET catalog_committed_at = greatest(requested_at, statement_timestamp())
              WHERE id = @id AND user_id = @user_id AND completed_at IS NULL AND catalog_committed_at IS NULL
              RETURNING keycloak_revoked_at IS NOT NULL
              """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", operationId);
        command.Parameters.AddWithValue("user_id", userId);
        if (keycloakLease is { } lease)
        {
            command.Parameters.AddWithValue("lease", lease);
        }

        return await command.ExecuteScalarAsync(cancellationToken) is bool ready ? ready : null;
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
            await connection.DisposeAsync();
        }
    }
}
