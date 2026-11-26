using CSharpFunctionalExtensions;
using Npgsql;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Infrastructure.Reconciliation;

/// <summary>Долговечное представление административной сверки пользователя с Keycloak.</summary>
/// <param name="Id">Идентификатор сверки.</param>
/// <param name="UserId">Идентификатор доменного пользователя.</param>
/// <param name="RequestedAt">Время постановки сверки.</param>
/// <param name="CompletedAt">Время завершения сверки.</param>
/// <param name="Outcome">Итоговый статус сверки (<c>in_sync</c>, <c>revoked</c>, <c>keycloak_disabled_drift</c>).</param>
/// <param name="KeycloakFailure">Безопасный код последней ошибки Admin REST или привязки.</param>
public sealed record IdentityKeycloakReconciliation(
    Guid Id,
    Guid UserId,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt,
    string? Outcome,
    string? KeycloakFailure);

/// <summary>Результат пакетной постановки сверок для исторических деактиваций.</summary>
/// <param name="EnqueuedCount">Количество поставленных в очередь операций сверки.</param>
/// <param name="ReconciliationIds">Идентификаторы созданных операций сверки.</param>
public sealed record HistoricalReconciliationBatch(int EnqueuedCount, IReadOnlyList<Guid> ReconciliationIds);

/// <summary>Запускает и читает административные сверки привязок и исторических деактиваций с Keycloak.</summary>
public sealed class IdentityKeycloakReconciliationService(NpgsqlDataSource source)
{
    private const int MaxBatchLimit = 500;

    /// <summary>Запускает или возвращает текущую ожидающую сверку для одного пользователя.</summary>
    public async Task<Result<Guid, DomainError>> RequestAsync(
        Guid userId, Guid actorId, CancellationToken cancellationToken = default)
    {
        await using var connection = await source.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var (actor, target) =
            await LockActorAndTargetAsync(connection, transaction, actorId, userId, cancellationToken);
        if (actor is not { IsActive: true, IsDeleted: false, Role: "admin" })
        {
            return Result.Failure<Guid, DomainError>(
                DomainError.Forbidden("identity_admin_required", "Требуется активный администратор"));
        }

        if (target is null)
        {
            return Result.Failure<Guid, DomainError>(
                DomainError.NotFound("user_not_found", "Пользователь не найден"));
        }

        if (target.PendingDeactivationId.HasValue)
        {
            return Result.Failure<Guid, DomainError>(UserErrors.DeactivationPending());
        }

        if (target.PendingReactivationId.HasValue)
        {
            return Result.Failure<Guid, DomainError>(UserErrors.ReactivationPending());
        }

        await using (var existing = new NpgsqlCommand("""
                                                      SELECT id FROM identity_keycloak_reconciliations
                                                      WHERE user_id = @user_id AND completed_at IS NULL
                                                      """, connection, transaction))
        {
            existing.Parameters.AddWithValue("user_id", userId);
            if (await existing.ExecuteScalarAsync(cancellationToken) is Guid pending)
            {
                return Result.Success<Guid, DomainError>(pending);
            }
        }

        var id = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand("""
                                                    INSERT INTO identity_keycloak_reconciliations
                                                        (id, user_id, requested_at, keycloak_issuer, keycloak_subject)
                                                    SELECT @id, @user_id, statement_timestamp(), link.issuer, link.subject
                                                    FROM (SELECT @user_id AS id) AS target
                                                    LEFT JOIN identity_keycloak_links AS link ON link.user_id = target.id
                                                    """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("user_id", userId);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var audit = new NpgsqlCommand("""
                                                   INSERT INTO user_audit_logs (user_id, actor_user_id, action, description)
                                                   VALUES (@user_id, @actor_id, 'keycloak_reconciliation_requested',
                                                           'Запрошена административная сверка привязки и статуса Keycloak')
                                                   """, connection, transaction))
        {
            audit.Parameters.AddWithValue("user_id", userId);
            audit.Parameters.AddWithValue("actor_id", actorId);
            await audit.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return Result.Success<Guid, DomainError>(id);
    }

    /// <summary>
    /// Ставит в очередь сверку связанных неактивных и удалённых пользователей, у которых нет подтверждённого отзыва Keycloak
    /// после последней завершённой реактивации.
    /// </summary>
    public async Task<Result<HistoricalReconciliationBatch, DomainError>> EnqueueHistoricalDeactivationsAsync(
        Guid actorId, int limit = 100, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > MaxBatchLimit)
        {
            return Result.Failure<HistoricalReconciliationBatch, DomainError>(
                DomainError.Validation("invalid_reconciliation_limit",
                    $"Лимит должен быть в диапазоне 1..{MaxBatchLimit}"));
        }

        await using var connection = await source.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var verifyAdmin = new NpgsqlCommand("""
                                                         SELECT 1 FROM users
                                                         WHERE id = @actor_id AND is_active AND NOT is_deleted AND role = 'admin'
                                                         FOR SHARE
                                                         """, connection, transaction))
        {
            verifyAdmin.Parameters.AddWithValue("actor_id", actorId);
            if (await verifyAdmin.ExecuteScalarAsync(cancellationToken) is null)
            {
                return Result.Failure<HistoricalReconciliationBatch, DomainError>(
                    DomainError.Forbidden("identity_admin_required", "Требуется активный администратор"));
            }
        }

        var candidates = new List<(Guid UserId, string Issuer, Guid Subject)>();
        await using (var find = new NpgsqlCommand("""
                                                  SELECT u.id, link.issuer, link.subject
                                                  FROM users AS u
                                                  JOIN identity_keycloak_links AS link ON link.user_id = u.id
                                                  WHERE (NOT u.is_active OR u.is_deleted)
                                                    AND u.pending_deactivation_id IS NULL
                                                    AND u.pending_reactivation_id IS NULL
                                                    AND NOT EXISTS (
                                                        SELECT 1 FROM identity_keycloak_reconciliations AS pending
                                                        WHERE pending.user_id = u.id AND pending.completed_at IS NULL
                                                    )
                                                    AND NOT EXISTS (
                                                        SELECT 1 FROM identity_deactivation_operations AS d
                                                        WHERE d.user_id = u.id
                                                          AND d.completed_at IS NOT NULL
                                                          AND d.keycloak_revoked_at IS NOT NULL
                                                          AND d.completed_at >= COALESCE((
                                                              SELECT MAX(r.completed_at)
                                                              FROM identity_reactivation_operations AS r
                                                              WHERE r.user_id = u.id AND r.completed_at IS NOT NULL
                                                          ), '-infinity'::timestamptz)
                                                    )
                                                    AND NOT EXISTS (
                                                        SELECT 1 FROM identity_keycloak_reconciliations AS done
                                                        WHERE done.user_id = u.id
                                                          AND done.completed_at IS NOT NULL
                                                          AND done.outcome = 'revoked'
                                                          AND done.completed_at >= COALESCE((
                                                              SELECT MAX(r.completed_at)
                                                              FROM identity_reactivation_operations AS r
                                                              WHERE r.user_id = u.id AND r.completed_at IS NOT NULL
                                                          ), '-infinity'::timestamptz)
                                                    )
                                                  ORDER BY u.updated_at, u.id
                                                  LIMIT @limit
                                                  FOR UPDATE OF u SKIP LOCKED
                                                  """, connection, transaction))
        {
            find.Parameters.AddWithValue("limit", limit);
            await using var reader = await find.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                candidates.Add((reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2)));
            }
        }

        var ids = new List<Guid>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var id = Guid.NewGuid();
            await using var insert = new NpgsqlCommand("""
                                                       INSERT INTO identity_keycloak_reconciliations
                                                           (id, user_id, requested_at, keycloak_issuer, keycloak_subject)
                                                       VALUES (@id, @user_id, statement_timestamp(), @issuer, @subject)
                                                       ON CONFLICT (user_id) WHERE completed_at IS NULL DO NOTHING
                                                       RETURNING id
                                                       """, connection, transaction);
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("user_id", candidate.UserId);
            insert.Parameters.AddWithValue("issuer", candidate.Issuer);
            insert.Parameters.AddWithValue("subject", candidate.Subject);
            if (await insert.ExecuteScalarAsync(cancellationToken) is Guid inserted)
            {
                ids.Add(inserted);
                await using var audit = new NpgsqlCommand("""
                                                          INSERT INTO user_audit_logs (user_id, actor_user_id, action, description)
                                                          VALUES (@user_id, @actor_id, 'keycloak_reconciliation_requested',
                                                                  'Запрошена пакетная сверка исторической деактивации с Keycloak')
                                                          """, connection, transaction);
                audit.Parameters.AddWithValue("user_id", candidate.UserId);
                audit.Parameters.AddWithValue("actor_id", actorId);
                await audit.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return Result.Success<HistoricalReconciliationBatch, DomainError>(
            new HistoricalReconciliationBatch(ids.Count, ids));
    }

    /// <summary>Читает статус сверки с актуальной проверкой администратора одним запросом.</summary>
    public async Task<Result<IdentityKeycloakReconciliation, DomainError>> ReadAsync(
        Guid actorId, Guid userId, Guid reconciliationId, CancellationToken cancellationToken = default)
    {
        await using var command = source.CreateCommand("""
                                                       SELECT rec.requested_at, rec.completed_at, rec.outcome, rec.keycloak_failure
                                                       FROM users AS actor
                                                       LEFT JOIN identity_keycloak_reconciliations AS rec
                                                           ON rec.id = @reconciliation_id AND rec.user_id = @user_id
                                                       WHERE actor.id = @actor_id AND actor.is_active AND NOT actor.is_deleted AND actor.role = 'admin'
                                                       """);
        command.Parameters.AddWithValue("actor_id", actorId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("reconciliation_id", reconciliationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return Result.Failure<IdentityKeycloakReconciliation, DomainError>(
                DomainError.Forbidden("identity_admin_required", "Требуется активный администратор"));
        }

        if (reader.IsDBNull(0))
        {
            return Result.Failure<IdentityKeycloakReconciliation, DomainError>(
                DomainError.NotFound("reconciliation_not_found", "Операция сверки не найдена"));
        }

        return Result.Success<IdentityKeycloakReconciliation, DomainError>(
            new IdentityKeycloakReconciliation(
                reconciliationId,
                userId,
                reader.GetFieldValue<DateTimeOffset>(0),
                reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
    }

    private static async Task<(LockedUser? Actor, LockedUser? Target)> LockActorAndTargetAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid actorId, Guid targetId,
        CancellationToken cancellationToken)
    {
        if (actorId == targetId)
        {
            var self = await LockUserAsync(connection, transaction, actorId, cancellationToken);
            return (self, self);
        }

        var actorFirst = actorId.CompareTo(targetId) < 0;
        var first = await LockUserAsync(connection, transaction, actorFirst ? actorId : targetId, cancellationToken);
        var second = await LockUserAsync(connection, transaction, actorFirst ? targetId : actorId, cancellationToken);
        return actorFirst ? (first, second) : (second, first);
    }

    private static async Task<LockedUser?> LockUserAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid id, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
                                                    SELECT role, is_active, is_deleted, pending_deactivation_id, pending_reactivation_id
                                                    FROM users WHERE id = @id FOR UPDATE
                                                    """, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new LockedUser(reader.GetString(0), reader.GetBoolean(1), reader.GetBoolean(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3),
                reader.IsDBNull(4) ? null : reader.GetGuid(4))
            : null;
    }

    private sealed record LockedUser(
        string Role,
        bool IsActive,
        bool IsDeleted,
        Guid? PendingDeactivationId,
        Guid? PendingReactivationId);
}
