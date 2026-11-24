using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Infrastructure.Repositories;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Имитирует исключение после настоящей записи проекции в ещё не завершённой транзакции.
/// </summary>
/// <param name="actual">Настоящий EF Core-репозиторий.</param>
/// <param name="probe">Управление единственным тестовым сбоем.</param>
internal sealed class FailingOwnerReadModel(PostgresOwnerReadModel actual, ProjectionFailureProbe probe) : IOwnerReadModel
{
    /// <inheritdoc />
    public Task<OwnerSnapshot?> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return actual.GetAsync(userId, cancellationToken);
    }

    /// <inheritdoc />
    public Task<OwnerSnapshot?> LockForWriteAsync(Guid userId, CancellationToken cancellationToken = default) =>
        actual.LockForWriteAsync(userId, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> ApplyAsync(
        Guid userId,
        string? role,
        bool? isActive,
        long outboxId,
        CancellationToken cancellationToken = default)
    {
        var result = await actual.ApplyAsync(userId, role, isActive, outboxId, cancellationToken);
        if (outboxId == probe.Version && Interlocked.Exchange(ref probe.Remaining, 0) == 1)
        {
            probe.Written.TrySetResult();
            await probe.Release.Task.WaitAsync(cancellationToken);
            throw new InvalidOperationException("Simulated failure after owner mutation.");
        }

        return result;
    }
}
