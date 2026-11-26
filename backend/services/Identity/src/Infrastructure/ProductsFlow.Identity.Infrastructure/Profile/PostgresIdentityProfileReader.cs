using CSharpFunctionalExtensions;
using Npgsql;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Infrastructure.Profile;

/// <summary>Читает минимальный профиль неудалённого пользователя Identity напрямую из PostgreSQL.</summary>
/// <param name="dataSource">Пул подключений PostgreSQL Identity.</param>
public sealed class PostgresIdentityProfileReader(NpgsqlDataSource dataSource) : IIdentityProfileReader
{
    /// <inheritdoc />
    public async Task<Result<UserProfileView, DomainError>> GetProfileAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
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
