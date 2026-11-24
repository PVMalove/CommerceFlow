using EFCore.PostgresExtensions.Enums;
using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.DomainEvents;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Kernel.Platform.EventSourcing;
using ProductsFlow.Persistence.Postgres.EventSourcing;

namespace ProductsFlow.Catalog.Infrastructure.EventSourcing;

/// <summary>
/// Импортирует исходное состояние старых товаров и восстанавливает витрину без повторной публикации истории.
/// </summary>
/// <param name="context">Отдельный scoped-контекст служебной операции без активной внешней транзакции.</param>
/// <param name="events">Хранилище потоков на том же контексте и физической транзакции.</param>
/// <param name="codec">Сериализация внутренних событий товара.</param>
/// <param name="clock">Часы фиксации импортированного исходного состояния.</param>
/// <param name="projection">Отображение предметного состояния в витрину.</param>
internal sealed class CatalogProductEventMaintenance(
    CatalogDbContext context,
    PostgresEventStore<CatalogDbContext> events,
    ProductEventCodec codec,
    TimeProvider clock,
    ProductProjection projection) : ICatalogProductEventMaintenance
{
    /// <inheritdoc />
    public Task<bool> HasUnimportedProductsAsync(CancellationToken cancellationToken = default)
    {
        return events.FindMissingStreams(context.Products.Select(row => row.Id), Product.AggregateTypeName)
            .AnyAsync(cancellationToken);
    }

    /// <summary>
    /// Импортирует пакет товаров без истории одним исходным событием на товар, сохраняя поисковую ревизию.
    /// </summary>
    /// <param name="batchSize">Максимальный размер пакета от 1 до 1000; строки других транзакций пропускаются.</param>
    /// <param name="cancellationToken">Токен отмены; незавершённый пакет откатывается целиком.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит число импортированных товаров; <c>0</c> возможно при отсутствии свободных строк.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="batchSize"/> вне допустимого диапазона.</exception>
    /// <exception cref="InvalidDataException">Старое состояние не удовлетворяет инвариантам восстановленного агрегата.</exception>
    public async Task<int> ImportBatchAsync(int batchSize = 100, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 1000);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var missing = events.FindMissingStreams(context.Products.Select(row => row.Id), Product.AggregateTypeName);
            var rows = await context.Products.Where(row => missing.Contains(row.Id)).OrderBy(row => row.Id)
                .Take(batchSize).ForUpdate(LockBehavior.SkipLocked).ToArrayAsync(cancellationToken);
            var imported = 0;
            foreach (var row in rows)
            {
                var state = projection.State(row);
                var baseline = new ProductImportedEvent(
                    Guid.NewGuid(),
                    state.Id,
                    state.OwnerId,
                    state.SearchRevision,
                    state,
                    clock.GetUtcNow());

                _ = Product.FromHistory([baseline]);
                var result = await events.AppendAsync(
                    new EventStreamId(Product.AggregateTypeName, row.Id),
                    0,
                    codec.Encode([baseline]),
                    cancellationToken);

                if (result.IsSuccess)
                {
                    imported++;
                }
            }

            await transaction.CommitAsync(cancellationToken);
            return imported;
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// Импортирует доступные старые записи пакетами без изменения аудита и outbox.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены между пакетами и внутри транзакции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит общее число импортированных товаров.</returns>
    /// <exception cref="InvalidOperationException">Остались записи, занятые другой транзакцией; команду требуется повторить после её завершения.</exception>
    public async Task<long> ImportAllAsync(CancellationToken cancellationToken = default)
    {
        long total = 0;
        while (true)
        {
            var count = await ImportBatchAsync(cancellationToken: cancellationToken);
            total = checked(total + count);
            if (count == 0)
            {
                break;
            }
        }

        if (await events.FindMissingStreams(context.Products.Select(row => row.Id), Product.AggregateTypeName)
                .AnyAsync(cancellationToken))
        {
            throw new InvalidOperationException(
                "Some legacy products are locked; repeat the import after concurrent operations finish.");
        }

        return total;
    }

    /// <summary>
    /// Восстанавливает строку витрины из истории либо удаляет её для терминально удалённого товара.
    /// </summary>
    /// <param name="productId">Идентификатор потока товара.</param>
    /// <param name="cancellationToken">Токен отмены восстановления.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит <c>false</c> при отсутствии потока, иначе <c>true</c>.</returns>
    public async Task<bool> RebuildAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            // Порядок блокировок совпадает с обычной записью: сначала проекция, затем head потока.
            var row = await context.Products.Where(row => row.Id == productId).ForUpdate()
                .SingleOrDefaultAsync(cancellationToken);
            var stream = await events.ReadAsync(
                new EventStreamId(Product.AggregateTypeName, productId),
                forUpdate: true,
                cancellationToken);
            if (stream is null)
            {
                return false;
            }

            var product = codec.Restore(stream);
            if (product.IsDeleted)
            {
                if (row is not null)
                {
                    context.Products.Remove(row);
                }
            }
            else if (row is null)
            {
                context.Products.Add(projection.Create(product.Snapshot()));
            }
            else
            {
                projection.Apply(product.Snapshot(), row);
            }

            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// Восстанавливает витрину всех потоков товара, включая сохранённые удаления.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены между независимыми транзакциями восстановления.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит число обработанных потоков.</returns>
    public async Task<int> RebuildAllAsync(CancellationToken cancellationToken = default)
    {
        var ids = await events.QueryStreamIds(Product.AggregateTypeName).OrderBy(id => id)
            .ToArrayAsync(cancellationToken);
        foreach (var id in ids)
        {
            await RebuildAsync(id, cancellationToken);
        }

        return ids.Length;
    }
}
