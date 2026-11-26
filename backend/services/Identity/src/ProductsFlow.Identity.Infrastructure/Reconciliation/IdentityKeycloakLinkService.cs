using CSharpFunctionalExtensions;
using Npgsql;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Infrastructure.Reconciliation;

/// <summary>Доверенная связь доменного пользователя с субъектом Keycloak.</summary>
/// <param name="UserId">Доменный UUID пользователя.</param>
/// <param name="Issuer">Точный HTTPS issuer realm.</param>
/// <param name="Subject">UUID субъекта в Keycloak.</param>
/// <param name="CreatedAt">Время создания привязки.</param>
/// <param name="VerifiedAt">Время последнего подтверждения защищённого атрибута <c>pf_user_id</c> через Admin REST.</param>
public sealed record IdentityKeycloakLink(
    Guid UserId,
    string Issuer,
    Guid Subject,
    DateTimeOffset CreatedAt,
    DateTimeOffset? VerifiedAt);

/// <summary>Результат административного provisioning привязки Keycloak.</summary>
/// <param name="Link">Сохранённая привязка.</param>
/// <param name="ReconciliationId">Идентификатор автоматически поставленной или уже ожидающей сверки, если нет активной операции жизненного цикла.</param>
/// <param name="Created"><c>true</c>, если создана новая связь; <c>false</c> при идемпотентном повторе.</param>
public sealed record ProvisionKeycloakLinkResult(
    IdentityKeycloakLink Link,
    Guid? ReconciliationId,
    bool Created);

/// <summary>Управляет административным provisioning и чтением привязок <c>identity_keycloak_links</c>.</summary>
public sealed class IdentityKeycloakLinkService(NpgsqlDataSource source)
{
    /// <summary>
    /// Фиксирует доверенную связь <c>(user_id, issuer, subject)</c>, пробуждает ожидающие операции с <c>binding_missing</c>
    /// либо ставит сверку <c>pf_user_id</c> и статуса Keycloak.
    /// </summary>
    public async Task<Result<ProvisionKeycloakLinkResult, DomainError>> ProvisionAsync(
        Guid userId,
        string issuer,
        Guid subject,
        Guid actorId,
        string trustedAuthority,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(trustedAuthority)
            || !string.Equals(issuer, trustedAuthority, StringComparison.Ordinal)
            || subject == Guid.Empty)
        {
            return Result.Failure<ProvisionKeycloakLinkResult, DomainError>(
                DomainError.Validation("invalid_keycloak_link",
                    "Требуется доверенный issuer realm и непустой UUID субъекта"));
        }

        await using var connection = await source.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var (actor, user) = await LockActorAndTargetAsync(connection, transaction, actorId, userId, cancellationToken);
        if (actor is not { IsActive: true, IsDeleted: false, Role: "admin" })
        {
            return Result.Failure<ProvisionKeycloakLinkResult, DomainError>(
                DomainError.Forbidden("identity_admin_required", "Требуется активный администратор"));
        }

        if (user is null)
        {
            return Result.Failure<ProvisionKeycloakLinkResult, DomainError>(
                DomainError.NotFound("user_not_found", "Пользователь не найден"));
        }

        if (user.IsDeleted)
        {
            return Result.Failure<ProvisionKeycloakLinkResult, DomainError>(UserErrors.UserDeleted());
        }

        var existing = await ReadLinkForUserAsync(connection, transaction, userId, cancellationToken);
        if (existing is not null)
        {
            if (string.Equals(existing.Issuer, issuer, StringComparison.Ordinal) && existing.Subject == subject)
            {
                var pendingId =
                    await ReadPendingReconciliationIdAsync(connection, transaction, userId, cancellationToken);
                return Result.Success<ProvisionKeycloakLinkResult, DomainError>(
                    new ProvisionKeycloakLinkResult(existing, pendingId, Created: false));
            }

            return Result.Failure<ProvisionKeycloakLinkResult, DomainError>(
                DomainError.Conflict("keycloak_link_conflict",
                    "Для пользователя уже зафиксирована другая привязка Keycloak"));
        }

        if (await HasConflictingInFlightTargetAsync(connection, transaction, user, issuer, subject, cancellationToken))
        {
            return Result.Failure<ProvisionKeycloakLinkResult, DomainError>(
                DomainError.Conflict("keycloak_link_conflict",
                    "Текущая операция уже привязана к другому субъекту Keycloak"));
        }

        IdentityKeycloakLink created;
        try
        {
            await using var insert = new NpgsqlCommand("""
                                                       INSERT INTO identity_keycloak_links (user_id, issuer, subject, created_by)
                                                       VALUES (@user_id, @issuer, @subject, @actor_id)
                                                       RETURNING created_at, verified_at
                                                       """, connection, transaction);
            insert.Parameters.AddWithValue("user_id", userId);
            insert.Parameters.AddWithValue("issuer", issuer);
            insert.Parameters.AddWithValue("subject", subject);
            insert.Parameters.AddWithValue("actor_id", actorId);
            await using var reader = await insert.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            created = new IdentityKeycloakLink(userId, issuer, subject,
                reader.GetFieldValue<DateTimeOffset>(0),
                reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1));
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Result.Failure<ProvisionKeycloakLinkResult, DomainError>(
                DomainError.Conflict("keycloak_subject_already_linked",
                    "Этот субъект Keycloak уже привязан к другой учётной записи"));
        }

        await AppendAuditAsync(connection, transaction, userId, actorId, "keycloak_link_provisioned",
            "Зафиксирована доверенная привязка пользователя к субъекту Keycloak", cancellationToken);

        Guid? reconciliationId = null;
        if (user.PendingDeactivationId is { } pendingDeactivation)
        {
            await WakeUpPendingOperationAsync(connection, transaction, "identity_deactivation_operations",
                "keycloak_revoked_at", pendingDeactivation, cancellationToken);
        }
        else if (user.PendingReactivationId is { } pendingReactivation)
        {
            await WakeUpPendingOperationAsync(connection, transaction, "identity_reactivation_operations",
                "keycloak_enabled_at", pendingReactivation, cancellationToken);
        }
        else
        {
            reconciliationId =
                await EnqueueReconciliationAsync(connection, transaction, userId, issuer, subject, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return Result.Success<ProvisionKeycloakLinkResult, DomainError>(
            new ProvisionKeycloakLinkResult(created, reconciliationId, Created: true));
    }

    /// <summary>Читает привязку пользователя с проверкой актуального администратора одним запросом.</summary>
    public async Task<Result<IdentityKeycloakLink, DomainError>> ReadAsync(
        Guid actorId, Guid userId, CancellationToken cancellationToken = default)
    {
        await using var command = source.CreateCommand("""
                                                       SELECT link.issuer, link.subject, link.created_at, link.verified_at
                                                       FROM users AS actor
                                                       LEFT JOIN identity_keycloak_links AS link ON link.user_id = @user_id
                                                       WHERE actor.id = @actor_id AND actor.is_active AND NOT actor.is_deleted AND actor.role = 'admin'
                                                       """);
        command.Parameters.AddWithValue("actor_id", actorId);
        command.Parameters.AddWithValue("user_id", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return Result.Failure<IdentityKeycloakLink, DomainError>(
                DomainError.Forbidden("identity_admin_required", "Требуется активный администратор"));
        }

        if (reader.IsDBNull(0))
        {
            return Result.Failure<IdentityKeycloakLink, DomainError>(
                DomainError.NotFound("keycloak_link_not_found", "Привязка Keycloak не найдена"));
        }

        return Result.Success<IdentityKeycloakLink, DomainError>(
            new IdentityKeycloakLink(userId, reader.GetString(0), reader.GetGuid(1),
                reader.GetFieldValue<DateTimeOffset>(2),
                reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3)));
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

    private static async Task<IdentityKeycloakLink?> ReadLinkForUserAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
                                                    SELECT issuer, subject, created_at, verified_at
                                                    FROM identity_keycloak_links WHERE user_id = @user_id
                                                    """, connection, transaction);
        command.Parameters.AddWithValue("user_id", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new IdentityKeycloakLink(userId, reader.GetString(0), reader.GetGuid(1),
                reader.GetFieldValue<DateTimeOffset>(2),
                reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3))
            : null;
    }

    private static async Task<bool> HasConflictingInFlightTargetAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LockedUser user, string issuer, Guid subject,
        CancellationToken cancellationToken)
    {
        if (user.PendingDeactivationId is { } deactId
            && await HasDifferentTargetAsync(connection, transaction, "identity_deactivation_operations", deactId,
                issuer, subject, cancellationToken))
        {
            return true;
        }

        return user.PendingReactivationId is { } reactId
               && await HasDifferentTargetAsync(connection, transaction, "identity_reactivation_operations", reactId,
                   issuer, subject, cancellationToken);
    }

    private static async Task<bool> HasDifferentTargetAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string table, Guid operationId,
        string issuer, Guid subject, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"""
                                                     SELECT keycloak_issuer, keycloak_subject FROM {table} WHERE id = @id
                                                     """, connection, transaction);
        command.Parameters.AddWithValue("id", operationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(0) || reader.IsDBNull(1))
        {
            return false;
        }

        return !string.Equals(reader.GetString(0), issuer, StringComparison.Ordinal) || reader.GetGuid(1) != subject;
    }

    private static async Task WakeUpPendingOperationAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string table, string completedColumn,
        Guid operationId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"""
                                                     UPDATE {table}
                                                     SET keycloak_next_attempt_at = statement_timestamp()
                                                     WHERE id = @id AND completed_at IS NULL AND {completedColumn} IS NULL
                                                       AND keycloak_lease_id IS NULL AND keycloak_failure = 'binding_missing'
                                                     """, connection, transaction);
        command.Parameters.AddWithValue("id", operationId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<Guid> EnqueueReconciliationAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, string issuer, Guid subject,
        CancellationToken cancellationToken)
    {
        var candidate = Guid.NewGuid();
        await using var command = new NpgsqlCommand("""
                                                    INSERT INTO identity_keycloak_reconciliations
                                                        (id, user_id, requested_at, keycloak_issuer, keycloak_subject)
                                                    VALUES (@id, @user_id, statement_timestamp(), @issuer, @subject)
                                                    ON CONFLICT (user_id) WHERE completed_at IS NULL DO NOTHING
                                                    RETURNING id
                                                    """, connection, transaction);
        command.Parameters.AddWithValue("id", candidate);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("issuer", issuer);
        command.Parameters.AddWithValue("subject", subject);
        if (await command.ExecuteScalarAsync(cancellationToken) is Guid inserted)
        {
            return inserted;
        }

        return (await ReadPendingReconciliationIdAsync(connection, transaction, userId, cancellationToken))!.Value;
    }

    private static async Task<Guid?> ReadPendingReconciliationIdAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
                                                    SELECT id FROM identity_keycloak_reconciliations
                                                    WHERE user_id = @user_id AND completed_at IS NULL
                                                    """, connection, transaction);
        command.Parameters.AddWithValue("user_id", userId);
        return await command.ExecuteScalarAsync(cancellationToken) is Guid id ? id : null;
    }

    private static async Task AppendAuditAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid userId, Guid actorId,
        string action, string description, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
                                                    INSERT INTO user_audit_logs (user_id, actor_user_id, action, description)
                                                    VALUES (@user_id, @actor_id, @action, @description)
                                                    """, connection, transaction);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("actor_id", actorId);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("description", description);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private sealed record LockedUser(
        string Role,
        bool IsActive,
        bool IsDeleted,
        Guid? PendingDeactivationId,
        Guid? PendingReactivationId);
}
