using System.Diagnostics;
using Npgsql;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Infrastructure.Observability;

namespace ProductsFlow.Identity.Infrastructure.Reconciliation;

/// <summary>Проверенный снимок состояния профиля пользователя в Keycloak.</summary>
/// <param name="Enabled">Признак активности учётной записи в Keycloak.</param>
public sealed record KeycloakProfileInspection(bool Enabled);

/// <summary>Проверяет привязку <c>pf_user_id</c> и состояние учётной записи в Keycloak без её изменения.</summary>
public interface IKeycloakAccountInspector
{
    /// <summary>Возвращает проверенный снимок профиля либо безопасную причину повтора.</summary>
    Task<(KeycloakProfileInspection? Profile, KeycloakRevocationFailure? Failure)> InspectAsync(
        string issuer, Guid subject, Guid userId, CancellationToken cancellationToken);
}

/// <summary>Обрабатывает долговечную очередь сверок привязок и исторических деактиваций вне транзакций БД.</summary>
public sealed class KeycloakReconciliationJobs(
    NpgsqlDataSource source,
    IKeycloakAccountRevoker revoker,
    IKeycloakAccountInspector inspector,
    TimeProvider clock)
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RequestBudget = TimeSpan.FromSeconds(25);

    private const string ClaimSql = """
                                    WITH due AS (
                                        SELECT operation.id, link.issuer, link.subject, u.is_active, u.is_deleted
                                        FROM identity_keycloak_reconciliations AS operation
                                        JOIN users AS u ON u.id = operation.user_id
                                        LEFT JOIN identity_keycloak_links AS link ON link.user_id = operation.user_id
                                        WHERE operation.completed_at IS NULL
                                          AND COALESCE(operation.keycloak_next_attempt_at, operation.requested_at) <= @now
                                          AND u.pending_deactivation_id IS NULL
                                          AND u.pending_reactivation_id IS NULL
                                        ORDER BY COALESCE(operation.keycloak_next_attempt_at, operation.requested_at), operation.id
                                        LIMIT 1 FOR UPDATE OF operation SKIP LOCKED
                                    )
                                    UPDATE identity_keycloak_reconciliations AS operation
                                    SET keycloak_lease_id = @lease, keycloak_next_attempt_at = @until,
                                        keycloak_issuer = COALESCE(operation.keycloak_issuer, due.issuer),
                                        keycloak_subject = COALESCE(operation.keycloak_subject, due.subject),
                                        keycloak_attempts = least(operation.keycloak_attempts + 1, 1000000)
                                    FROM due WHERE operation.id = due.id
                                    RETURNING operation.id, operation.user_id, operation.keycloak_issuer,
                                              operation.keycloak_subject, operation.keycloak_attempts, due.is_active, due.is_deleted
                                    """;

    /// <summary>Арендует и выполняет до одной сверки. Повторы и рестарт продолжают ту же операцию.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var lease = Guid.NewGuid();
        var job = await ClaimAsync(lease, cancellationToken);
        if (job is null)
        {
            return false;
        }

        using var activity =
            IdentityLifecycleTelemetry.ActivitySource.StartActivity("identity.keycloak.reconciliation");
        var started = Stopwatch.GetTimestamp();
        if (job.Issuer is null || !job.Subject.HasValue)
        {
            await RescheduleAsync(job, lease, KeycloakRevocationFailure.BindingMissing, cancellationToken);
            IdentityLifecycleTelemetry.RecordKeycloakOperation("reconciliation", "binding_missing",
                Stopwatch.GetElapsedTime(started));
            return true;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(RequestBudget);

        KeycloakRevocationFailure? failure;
        string? outcome = null;
        try
        {
            if (!job.IsActive || job.IsDeleted)
            {
                failure = await revoker.RevokeAsync(job.Issuer, job.Subject.Value, job.UserId, deadline.Token);
                if (failure is null)
                {
                    outcome = "revoked";
                }
            }
            else
            {
                var (profile, inspectFailure) = await inspector.InspectAsync(
                    job.Issuer, job.Subject.Value, job.UserId, deadline.Token);
                failure = inspectFailure;
                if (failure is null)
                {
                    // Never auto-enable a Keycloak-disabled profile: preserve emergency kill-switch and surface drift.
                    outcome = profile!.Enabled ? "in_sync" : "keycloak_disabled_drift";
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            failure = KeycloakRevocationFailure.Unavailable;
        }

        if (failure is { } reason)
        {
            var tag = IdentityLifecycleTelemetry.FailureTag(reason);
            activity?.SetTag("identity.keycloak.outcome", tag);
            await RescheduleAsync(job, lease, reason, cancellationToken);
            IdentityLifecycleTelemetry.RecordKeycloakOperation("reconciliation", tag,
                Stopwatch.GetElapsedTime(started));
            return true;
        }

        var recordedOutcome = await CompleteOrDeferAsync(job, lease, outcome!, cancellationToken);
        activity?.SetTag("identity.keycloak.outcome", recordedOutcome);
        IdentityLifecycleTelemetry.RecordKeycloakOperation("reconciliation", recordedOutcome,
            Stopwatch.GetElapsedTime(started));
        return true;
    }

    private async Task<Job?> ClaimAsync(Guid lease, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var command = source.CreateCommand(ClaimSql);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("lease", lease);
        command.Parameters.AddWithValue("until", now + LeaseDuration);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new Job(reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetInt32(4),
                reader.GetBoolean(5), reader.GetBoolean(6))
            : null;
    }

    private async Task<string> CompleteOrDeferAsync(Job job, Guid lease, string outcome,
        CancellationToken cancellationToken)
    {
        await using var connection = await source.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var lockUser = new NpgsqlCommand("""
                                                      SELECT is_active, is_deleted, pending_deactivation_id, pending_reactivation_id
                                                      FROM users WHERE id = @user_id FOR UPDATE
                                                      """, connection, transaction))
        {
            lockUser.Parameters.AddWithValue("user_id", job.UserId);
            await using var reader = await lockUser.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return "deferred";
            }

            var currentActive = reader.GetBoolean(0);
            var currentDeleted = reader.GetBoolean(1);
            var hasPendingLifecycle = !reader.IsDBNull(2) || !reader.IsDBNull(3);
            if (hasPendingLifecycle || currentActive != job.IsActive || currentDeleted != job.IsDeleted)
            {
                await reader.DisposeAsync();
                await DeferAsync(connection, transaction, job.Id, lease, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return "deferred";
            }
        }

        await using (var complete = new NpgsqlCommand("""
                                                      UPDATE identity_keycloak_reconciliations
                                                      SET completed_at = greatest(requested_at, statement_timestamp()),
                                                          outcome = @outcome,
                                                          keycloak_lease_id = NULL,
                                                          keycloak_next_attempt_at = NULL,
                                                          keycloak_failure = NULL
                                                      WHERE id = @id AND completed_at IS NULL AND keycloak_lease_id = @lease
                                                      """, connection, transaction))
        {
            complete.Parameters.AddWithValue("id", job.Id);
            complete.Parameters.AddWithValue("lease", lease);
            complete.Parameters.AddWithValue("outcome", outcome);
            if (await complete.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                return "deferred";
            }
        }

        await using (var verifyLink = new NpgsqlCommand("""
                                                        UPDATE identity_keycloak_links
                                                        SET verified_at = statement_timestamp()
                                                        WHERE user_id = @user_id AND issuer = @issuer AND subject = @subject
                                                        """, connection, transaction))
        {
            verifyLink.Parameters.AddWithValue("user_id", job.UserId);
            verifyLink.Parameters.AddWithValue("issuer", job.Issuer!);
            verifyLink.Parameters.AddWithValue("subject", job.Subject!.Value);
            await verifyLink.ExecuteNonQueryAsync(cancellationToken);
        }

        var (auditAction, auditDescription) = outcome switch
        {
            "revoked" => ("keycloak_reconciled", "Сверка Keycloak: профиль отключён и сессии отозваны"),
            "keycloak_disabled_drift" => ("keycloak_disabled_drift",
                "Сверка Keycloak: профиль отключён в Keycloak при активном доменном пользователе"),
            _ => ("keycloak_reconciled", "Сверка Keycloak: привязка и статус подтверждены")
        };
        await using (var audit = new NpgsqlCommand("""
                                                   INSERT INTO user_audit_logs (user_id, actor_user_id, action, description)
                                                   VALUES (@user_id, @user_id, @action, @description)
                                                   """, connection, transaction))
        {
            audit.Parameters.AddWithValue("user_id", job.UserId);
            audit.Parameters.AddWithValue("action", auditAction);
            audit.Parameters.AddWithValue("description", auditDescription);
            await audit.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return outcome;
    }

    private async Task DeferAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid id, Guid lease,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
                                                    UPDATE identity_keycloak_reconciliations
                                                    SET keycloak_lease_id = NULL, keycloak_next_attempt_at = @retry
                                                    WHERE id = @id AND keycloak_lease_id = @lease AND completed_at IS NULL
                                                    """, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("lease", lease);
        command.Parameters.AddWithValue("retry", clock.GetUtcNow().AddSeconds(5));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task RescheduleAsync(Job job, Guid lease, KeycloakRevocationFailure reason,
        CancellationToken cancellationToken)
    {
        await using var command = source.CreateCommand("""
                                                       UPDATE identity_keycloak_reconciliations
                                                       SET keycloak_lease_id = NULL, keycloak_next_attempt_at = @retry, keycloak_failure = @failure
                                                       WHERE id = @id AND keycloak_lease_id = @lease AND completed_at IS NULL
                                                       """);
        command.Parameters.AddWithValue("id", job.Id);
        command.Parameters.AddWithValue("lease", lease);
        command.Parameters.AddWithValue("retry",
            clock.GetUtcNow() + ProductsFlow.Kernel.Platform.Outbox.Outbox.ComputeBackoff(job.Attempts));
        command.Parameters.AddWithValue("failure", reason switch
        {
            KeycloakRevocationFailure.BindingMissing => "binding_missing",
            KeycloakRevocationFailure.BindingMismatch => "binding_mismatch",
            KeycloakRevocationFailure.AccessDenied => "access_denied",
            _ => "keycloak_unavailable"
        });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private sealed record Job(
        Guid Id,
        Guid UserId,
        string? Issuer,
        Guid? Subject,
        int Attempts,
        bool IsActive,
        bool IsDeleted);
}
