using CSharpFunctionalExtensions;
using Npgsql;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Infrastructure.Reactivation;

/// <summary>Долговечное представление административной операции согласованной реактивации.</summary>
/// <param name="Id">Идентификатор операции.</param>
/// <param name="UserId">Идентификатор профиля.</param>
/// <param name="RequestedAt">Время принятия запроса.</param>
/// <param name="CompletedAt">Время финального коммита и активации в Identity.</param>
/// <param name="KeycloakEnabledAt">Время записи подтверждения включения профиля в Keycloak.</param>
/// <param name="KeycloakFailure">Безопасный код последней ошибки Keycloak.</param>
public sealed record IdentityReactivationOperation(
    Guid Id,
    Guid UserId,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? KeycloakEnabledAt,
    string? KeycloakFailure);

/// <summary>Читает статус согласованной реактивации с актуальной проверкой администратора одним запросом.</summary>
public sealed class IdentityReactivationOperations(NpgsqlDataSource source)
{
    /// <summary>Возвращает операцию указанного пользователя или безопасный отказ.</summary>
    public async Task<Result<IdentityReactivationOperation, DomainError>> ReadAsync(
        Guid actorId, Guid userId, Guid operationId, CancellationToken cancellationToken = default)
    {
        await using var command = source.CreateCommand("""
                                                       SELECT operation.requested_at, operation.completed_at, operation.keycloak_enabled_at,
                                                              operation.keycloak_failure
                                                       FROM users AS actor
                                                       LEFT JOIN identity_reactivation_operations AS operation
                                                           ON operation.id = @operation_id AND operation.user_id = @user_id
                                                       WHERE actor.id = @actor_id AND actor.is_active AND NOT actor.is_deleted AND actor.role = 'admin'
                                                       """);
        command.Parameters.AddWithValue("actor_id", actorId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("operation_id", operationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return Result.Failure<IdentityReactivationOperation, DomainError>(
                DomainError.Forbidden("identity_admin_required", "Требуется активный администратор"));
        }

        if (reader.IsDBNull(0))
        {
            return Result.Failure<IdentityReactivationOperation, DomainError>(
                DomainError.NotFound("reactivation_operation_not_found", "Операция не найдена"));
        }

        return Result.Success<IdentityReactivationOperation, DomainError>(
            new IdentityReactivationOperation(operationId, userId, reader.GetFieldValue<DateTimeOffset>(0),
                ReadTime(reader, 1), ReadTime(reader, 2),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
    }

    private static DateTimeOffset? ReadTime(NpgsqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetFieldValue<DateTimeOffset>(index);
}
