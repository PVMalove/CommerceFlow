using CSharpFunctionalExtensions;
using Npgsql;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Persistence.Postgres;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Infrastructure.Profile;

/// <summary>
/// Читает минимальный профиль неудалённого пользователя Identity из PostgreSQL
/// (через выделенный read-replica пул <see cref="IdentityReadOnlyDataSource"/> с fallback на primary).
/// </summary>
public sealed class PostgresIdentityProfileReader : IIdentityProfileReader
{
    private readonly NpgsqlDataSource dataSource;

    /// <summary>
    /// Создаёт читатель профилей поверх read-only источника <see cref="IdentityReadOnlyDataSource"/>.
    /// </summary>
    /// <param name="readOnlyDataSource">Источник соединений для read-only запросов Identity.</param>
    public PostgresIdentityProfileReader(IdentityReadOnlyDataSource readOnlyDataSource)
    {
        ArgumentNullException.ThrowIfNull(readOnlyDataSource);
        this.dataSource = readOnlyDataSource.DataSource;
    }

    /// <summary>
    /// Создаёт читатель профилей напрямую поверх <see cref="NpgsqlDataSource"/>.
    /// </summary>
    /// <param name="dataSource">Пул подключений PostgreSQL Identity.</param>
    public PostgresIdentityProfileReader(NpgsqlDataSource dataSource)
    {
        this.dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
    }

    /// <inheritdoc />
    public async Task<Result<UserProfileView, DomainError>> GetProfileAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        await using var command = this.dataSource.CreateCommand("""
                                                           SELECT role, is_active FROM users WHERE id = @id AND NOT is_deleted
                                                           """);
        command.Parameters.AddWithValue("id", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return Result.Failure<UserProfileView, DomainError>(
                DomainError.NotFound("user_not_found", "Пользователь не найден"));
        }

        return Result.Success<UserProfileView, DomainError>(
            new UserProfileView(userId, reader.GetString(0), reader.GetBoolean(1)));
    }
}
