using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.Repositories;
using ProductsFlow.Identity.Domain.Snapshots;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Identity.Infrastructure.Persistence;
using ProductsFlow.Identity.Infrastructure.Persistence.Models;
using ProductsFlow.Persistence.Postgres.EntityFramework;
using ProductsFlow.Persistence.Postgres.Outbox;

namespace ProductsFlow.Identity.Infrastructure.Repositories;

/// <summary>
/// Сохраняет пользователя, аудит и события через EF Core в общей транзакции.
/// </summary>
/// <param name="connection">Открытое подключение, принадлежащее unit of work.</param>
/// <param name="transaction">Транзакция вызывающей стороны.</param>
/// <param name="actorId">Инициатор; <c>null</c> выбирает самого пользователя.</param>
/// <param name="traceContext">Контекст трассировки либо <c>null</c>.</param>
public sealed class PostgresUserRepository(
    NpgsqlConnection connection,
    NpgsqlTransaction transaction,
    Guid? actorId = null,
    string? traceContext = null) : IUserRepository
{
    /// <inheritdoc />
    public async Task<bool> ExistsByEmailAsync(Email email, CancellationToken cancellationToken = default)
    {
        await using var context = await IdentityDbContext.AttachAsync(connection, transaction, cancellationToken);
        return await context.Users.AnyAsync(row => row.Email == email.Value, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<User?> GetByEmailAsync(Email email, CancellationToken cancellationToken = default)
    {
        await using var context = await IdentityDbContext.AttachAsync(connection, transaction, cancellationToken);
        var row = await context.Users.AsNoTracking().SingleOrDefaultAsync(row => row.Email == email.Value, cancellationToken);
        return row is null ? null : Restore(row);
    }

    /// <inheritdoc />
    public async Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var context = await IdentityDbContext.AttachAsync(connection, transaction, cancellationToken);
        var row = await context.Users.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        return row is null ? null : Restore(row);
    }

    /// <inheritdoc />
    public async Task<User?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var context = await IdentityDbContext.AttachAsync(connection, transaction, cancellationToken);
        var row = await context.Users.Where(row => row.Id == id).ForUpdate().AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : Restore(row);
    }

    /// <inheritdoc />
    public async Task AddAsync(User user, CancellationToken cancellationToken = default)
    {
        await using var context = await IdentityDbContext.AttachAsync(connection, transaction, cancellationToken);
        await PostgresAtomic.ExecuteAsync(context, async () =>
        {
            context.Users.Add(ToRow(user));
            await context.SaveChangesAsync(cancellationToken);
            Audit(context, user.Id, "registered", $"Зарегистрирован пользователь '{user.Email.Value}'");
            await context.SaveChangesAsync(cancellationToken);
            await PostgresEventOutbox.AppendAsync(connection, transaction, user.Events, traceContext, cancellationToken);
            return true;
        }, cancellationToken);
        user.PullEvents();
    }

    /// <inheritdoc />
    public async Task SaveAsync(User user, CancellationToken cancellationToken = default)
    {
        await using var context = await IdentityDbContext.AttachAsync(connection, transaction, cancellationToken);
        var version = await PostgresAtomic.ExecuteAsync(context, async () =>
        {
            var row = await context.Users.Where(row => row.Id == user.Id).ForUpdate().SingleOrDefaultAsync(cancellationToken);
            if (row is null || row.Version != user.Version)
            {
                throw new DbUpdateConcurrencyException("The Identity account changed after it was read.");
            }

            var previous = Restore(row);
            row.Email = user.Email.Value;
            row.PasswordHash = user.PasswordHash;
            row.Role = user.Role.ToString().ToLowerInvariant();
            row.IsActive = user.IsActive;
            row.IsDeleted = user.IsDeleted;
            row.PendingDeactivationId = user.PendingDeactivationId;
            row.PendingReactivationId = user.PendingReactivationId;
            row.Version = checked(row.Version + 1);
            row.UpdatedAt = DateTimeOffset.UtcNow;
            if (!previous.IsDeleted && user.IsDeleted)
            {
                Audit(context, user.Id, "deleted", "Учётная запись удалена и анонимизирована");
            }
            else
            {
                if (previous.PasswordHash != user.PasswordHash)
                {
                    Audit(context, user.Id, "password_changed", "Изменён пароль пользователя");
                }

                if (previous.PendingDeactivationId != user.PendingDeactivationId)
                {
                    await PersistDeactivationOperationAsync(user.Id, row.UpdatedAt,
                        previous.PendingDeactivationId, user.PendingDeactivationId, cancellationToken);
                    Audit(context, user.Id,
                        user.PendingDeactivationId.HasValue ? "deactivation_requested" : "deactivated",
                        user.PendingDeactivationId.HasValue
                            ? "Запрошены барьер Catalog и отзыв сессий Keycloak"
                            : "Подтверждены барьер Catalog и отзыв сессий Keycloak");
                }
                else if (previous.PendingReactivationId != user.PendingReactivationId)
                {
                    await PersistReactivationOperationAsync(user.Id, row.UpdatedAt,
                        previous.PendingReactivationId, user.PendingReactivationId, cancellationToken);
                    Audit(context, user.Id,
                        user.PendingReactivationId.HasValue ? "reactivation_requested" : "activated",
                        user.PendingReactivationId.HasValue
                            ? "Запрошена согласованная реактивация в Keycloak и Identity"
                            : "Подтверждена реактивация в Keycloak и Identity");
                }
                else if (previous.IsActive != user.IsActive)
                {
                    Audit(context, user.Id, user.IsActive ? "activated" : "deactivated",
                        user.IsActive ? "Пользователь активирован" : "Пользователь деактивирован");
                }

                if (previous.Role != user.Role)
                {
                    Audit(context, user.Id, "role_changed",
                        $"Роль пользователя изменена на '{user.Role.ToString().ToLowerInvariant()}'");
                }
            }

            await context.SaveChangesAsync(cancellationToken);
            await PostgresEventOutbox.AppendAsync(connection, transaction, user.Events, traceContext, cancellationToken);
            return row.Version;
        }, cancellationToken);
        user.AcceptChanges(version);
    }

    private async Task PersistDeactivationOperationAsync(Guid userId, DateTimeOffset timestamp,
        Guid? previous, Guid? pending, CancellationToken cancellationToken)
    {
        var sql = pending.HasValue
            ? """
              INSERT INTO identity_deactivation_operations
                  (id, user_id, requested_at, keycloak_issuer, keycloak_subject)
              SELECT @operation_id, @user_id, @timestamp, link.issuer, link.subject
              FROM (SELECT @user_id AS id) AS target
              LEFT JOIN identity_keycloak_links AS link ON link.user_id = target.id
              """
            : """
              UPDATE identity_deactivation_operations
              SET completed_at = greatest(requested_at, catalog_committed_at, keycloak_revoked_at, @timestamp)
              WHERE id = @operation_id AND user_id = @user_id AND completed_at IS NULL
                AND catalog_committed_at IS NOT NULL AND keycloak_revoked_at IS NOT NULL
              """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("operation_id", pending ?? previous!.Value);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("timestamp", timestamp);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new DbUpdateConcurrencyException("The Identity deactivation operation changed unexpectedly.");
        }
    }

    private async Task PersistReactivationOperationAsync(Guid userId, DateTimeOffset timestamp,
        Guid? previous, Guid? pending, CancellationToken cancellationToken)
    {
        var sql = pending.HasValue
            ? """
              INSERT INTO identity_reactivation_operations
                  (id, user_id, requested_at, keycloak_issuer, keycloak_subject, keycloak_next_attempt_at)
              SELECT @operation_id, @user_id, @timestamp, link.issuer, link.subject,
                     (SELECT CASE WHEN d.keycloak_attempts > 1
                                       AND d.keycloak_revoked_at + interval '30 seconds' > @timestamp
                                  THEN d.keycloak_revoked_at + interval '30 seconds' END
                      FROM identity_deactivation_operations AS d
                      WHERE d.user_id = target.id AND d.keycloak_revoked_at IS NOT NULL
                      ORDER BY d.keycloak_revoked_at DESC
                      LIMIT 1)
              FROM (SELECT @user_id AS id) AS target
              LEFT JOIN identity_keycloak_links AS link ON link.user_id = target.id
              """
            : """
              UPDATE identity_reactivation_operations
              SET completed_at = greatest(requested_at, keycloak_enabled_at, @timestamp)
              WHERE id = @operation_id AND user_id = @user_id AND completed_at IS NULL
                AND keycloak_enabled_at IS NOT NULL
              """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("operation_id", pending ?? previous!.Value);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("timestamp", timestamp);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new DbUpdateConcurrencyException("The Identity reactivation operation changed unexpectedly.");
        }
    }

    private void Audit(IdentityDbContext context, Guid userId, string action, string description) => context.Audit.Add(
        new UserAuditRow
            { UserId = userId, ActorUserId = actorId ?? userId, Action = action, Description = description });

    private static UserRow ToRow(User user) => new()
    {
        Id = user.Id,
        Email = user.Email.Value,
        PasswordHash = user.PasswordHash,
        Role = user.Role.ToString().ToLowerInvariant(),
        IsActive = user.IsActive,
        IsDeleted = user.IsDeleted,
        PendingDeactivationId = user.PendingDeactivationId,
        PendingReactivationId = user.PendingReactivationId,
        Version = user.Version,
        UpdatedAt = DateTimeOffset.UtcNow
    };

    private static User Restore(UserRow row)
    {
        var email = Email.Create(row.Email);
        if (email.IsFailure)
        {
            throw new InvalidDataException("Invalid email in stored user record.");
        }

        if (!Enum.TryParse<Role>(row.Role, true, out var role) || !Enum.IsDefined(role))
        {
            throw new InvalidDataException("Invalid role in stored user record.");
        }

        return User.Reconstitute(
            new UserState(row.Id, email.Value, row.PasswordHash, role, row.IsActive, row.IsDeleted)
            {
                PendingDeactivationId = row.PendingDeactivationId,
                PendingReactivationId = row.PendingReactivationId,
                Version = row.Version
            });
    }
}
