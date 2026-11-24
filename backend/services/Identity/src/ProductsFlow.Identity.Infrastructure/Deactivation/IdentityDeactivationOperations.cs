using CSharpFunctionalExtensions;
using Npgsql;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Infrastructure.Deactivation;

/// <summary>Долговечное представление административной операции деактивации.</summary>
/// <param name="Id">Идентификатор операции.</param>
/// <param name="UserId">Идентификатор профиля.</param>
/// <param name="RequestedAt">Время принятия запроса.</param>
/// <param name="CompletedAt">Время подтверждения Catalog или null для ожидания.</param>
public sealed record IdentityDeactivationOperation(Guid Id, Guid UserId, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt);

/// <summary>Читает статус деактивации с актуальной проверкой администратора одним запросом.</summary>
public sealed class IdentityDeactivationOperations(NpgsqlDataSource source)
{
    /// <summary>Возвращает операцию указанного пользователя или безопасный отказ.</summary>
    public async Task<Result<IdentityDeactivationOperation, DomainError>> ReadAsync(
        Guid actorId, Guid userId, Guid operationId, CancellationToken cancellationToken = default)
    {
        await using var command = source.CreateCommand("""
            SELECT operation.requested_at, operation.completed_at
            FROM users AS actor
            LEFT JOIN identity_deactivation_operations AS operation
                ON operation.id = @operation_id AND operation.user_id = @user_id
            WHERE actor.id = @actor_id AND actor.is_active AND NOT actor.is_deleted AND actor.role = 'admin'
            """);
        command.Parameters.AddWithValue("actor_id", actorId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("operation_id", operationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return Result.Failure<IdentityDeactivationOperation, DomainError>(
                DomainError.Forbidden("identity_admin_required", "Требуется активный администратор"));
        }

        if (reader.IsDBNull(0))
        {
            return Result.Failure<IdentityDeactivationOperation, DomainError>(
                DomainError.NotFound("deactivation_operation_not_found", "Операция не найдена"));
        }

        return Result.Success<IdentityDeactivationOperation, DomainError>(
            new IdentityDeactivationOperation(operationId, userId, reader.GetFieldValue<DateTimeOffset>(0),
                reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1)));
    }
}
