using Microsoft.EntityFrameworkCore;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Domain.ValueObjects;
using ProductsFlow.Order.Infrastructure.Persistence;

namespace ProductsFlow.Order.Infrastructure.Repositories;

/// <summary>
/// Хранение ключей оформления в текущей транзакции PostgreSQL.
/// </summary>
/// <param name="context">Контекст EF Core, разделяемый операциями текущей транзакции.</param>
public sealed class PostgresIdempotencyKeyRepository(OrderDbContext context) : IIdempotencyKeyRepository
{
    /// <summary>
    /// Возвращает запись идемпотентности, ограниченную пользователем и ключом.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="key">Ключ идемпотентности операции.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    public Task<IdempotencyKeyRecord?> GetAsync(Guid userId, string key, CancellationToken ct = default) =>
        context.IdempotencyKeys.AsNoTracking()
            .SingleOrDefaultAsync(record => record.UserId == userId && record.Key == key, ct);

    /// <summary>
    /// Возвращает запись идемпотентности по каноническому UUID ключа в пределах покупателя.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="keyUuid">Канонический UUID ключа идемпотентности.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись либо <c>null</c>.</returns>
    public Task<IdempotencyKeyRecord?> GetByUuidAsync(
        Guid userId,
        Guid keyUuid,
        CancellationToken cancellationToken = default) =>
        context.IdempotencyKeys.AsNoTracking()
            .SingleOrDefaultAsync(record => record.UserId == userId && record.KeyUuid == keyUuid, cancellationToken);

    /// <summary>
    /// Вставляет неизменяемую запись ключа; существующий ключ не перезаписывается.
    /// </summary>
    /// <param name="record">Неизменяемая запись ключа оформления.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует.</exception>
    public async Task SaveAsync(IdempotencyKeyRecord record, CancellationToken ct = default)
    {
        context.RequireTransaction();
        var keyUuid = record.KeyUuid;
        if (keyUuid is null && Guid.TryParse(record.Key, out var parsedUuid) && parsedUuid != Guid.Empty)
        {
            keyUuid = parsedUuid;
        }

        var normalized = record with
        {
            CreatedAt = record.CreatedAt.ToUniversalTime(),
            KeyUuid = keyUuid
        };
        var entry = context.IdempotencyKeys.Add(normalized);
        try
        {
            await context.SaveChangesAsync(ct);
        }
        finally
        {
            entry.State = EntityState.Detached;
        }
    }
}
