using System.Diagnostics;
using Npgsql;
using ProductsFlow.Identity.Infrastructure.Observability;

namespace ProductsFlow.Identity.Infrastructure.Deactivation;

/// <summary>Результат неуспешного отзыва, безопасный для журнала и статуса операции.</summary>
public enum KeycloakRevocationFailure
{
    /// <summary>Доверенная связь с Keycloak ещё не подготовлена.</summary>
    BindingMissing,

    /// <summary>Realm или профиль в Keycloak не совпадает со связью.</summary>
    BindingMismatch,

    /// <summary>У service account отсутствует доступ или его credentials отклонены.</summary>
    AccessDenied,

    /// <summary>Keycloak недоступен, отказал во временной операции или вернул неподходящие данные.</summary>
    Unavailable
}

/// <summary>Блокирует выдачу токенов и отзывает сессии одного связанного пользователя.</summary>
public interface IKeycloakAccountRevoker
{
    /// <summary>Возвращает null после успешной блокировки и отзыва или безопасную причину повтора.</summary>
    Task<KeycloakRevocationFailure?> RevokeAsync(string issuer, Guid subject, Guid userId,
        CancellationToken cancellationToken);
}

/// <summary>Обрабатывает долговечную очередь отзывов вне транзакций Identity.</summary>
public sealed class KeycloakRevocationJobs(
    NpgsqlDataSource source,
    IKeycloakAccountRevoker revoker,
    TimeProvider clock)
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RequestBudget = TimeSpan.FromSeconds(25);

    private const string ClaimSql = """
                                    WITH due AS (
                                        SELECT operation.id, link.issuer, link.subject
                                        FROM identity_deactivation_operations AS operation
                                        LEFT JOIN identity_keycloak_links AS link ON link.user_id = operation.user_id
                                        WHERE operation.completed_at IS NULL AND operation.keycloak_revoked_at IS NULL
                                          AND COALESCE(operation.keycloak_next_attempt_at, operation.requested_at) <= @now
                                        ORDER BY COALESCE(operation.keycloak_next_attempt_at, operation.requested_at), operation.id
                                        LIMIT 1 FOR UPDATE OF operation SKIP LOCKED
                                    )
                                    UPDATE identity_deactivation_operations AS operation
                                    SET keycloak_lease_id = @lease, keycloak_next_attempt_at = @until,
                                        keycloak_issuer = COALESCE(operation.keycloak_issuer, due.issuer),
                                        keycloak_subject = COALESCE(operation.keycloak_subject, due.subject),
                                        keycloak_attempts = least(operation.keycloak_attempts + 1, 1000000)
                                    FROM due WHERE operation.id = due.id
                                    RETURNING operation.id, operation.user_id, operation.keycloak_issuer,
                                              operation.keycloak_subject, operation.keycloak_attempts
                                    """;

    /// <summary>Арендует до одной записи. Повторы и рестарт продолжают ту же операцию.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var lease = Guid.NewGuid();
        var job = await ClaimAsync(lease, cancellationToken);
        if (job is null)
        {
            return false;
        }

        using var activity = IdentityLifecycleTelemetry.ActivitySource.StartActivity("identity.keycloak.revocation");
        var started = Stopwatch.GetTimestamp();
        KeycloakRevocationFailure? failure;
        if (job.Issuer is null || !job.Subject.HasValue)
        {
            failure = KeycloakRevocationFailure.BindingMissing;
        }
        else
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(RequestBudget);
            try
            {
                failure = await revoker.RevokeAsync(job.Issuer, job.Subject.Value, job.UserId, deadline.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                failure = KeycloakRevocationFailure.Unavailable;
            }
        }

        var outcome = failure is { } reasonTag ? IdentityLifecycleTelemetry.FailureTag(reasonTag) : "succeeded";
        activity?.SetTag("identity.keycloak.outcome", outcome);
        if (failure is { } reason)
        {
            await RescheduleAsync(job, lease, reason, cancellationToken);
        }
        else
        {
            await IdentityDeactivationCompletion.RecordAsync(source, job.UserId, job.Id, lease, null,
                cancellationToken);
        }

        IdentityLifecycleTelemetry.RecordKeycloakOperation("revocation", outcome, Stopwatch.GetElapsedTime(started));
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
                reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetInt32(4))
            : null;
    }

    private async Task RescheduleAsync(Job job, Guid lease, KeycloakRevocationFailure reason,
        CancellationToken cancellationToken)
    {
        await using var command = source.CreateCommand("""
                                                       UPDATE identity_deactivation_operations
                                                       SET keycloak_lease_id = NULL, keycloak_next_attempt_at = @retry, keycloak_failure = @failure
                                                       WHERE id = @id AND keycloak_lease_id = @lease AND keycloak_revoked_at IS NULL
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

    private sealed record Job(Guid Id, Guid UserId, string? Issuer, Guid? Subject, int Attempts);
}
