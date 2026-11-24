using System.Text.Json;
using CSharpFunctionalExtensions;
using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.EventSourcing;
using ProductsFlow.Persistence.Postgres.EntityFramework;
using ProductsFlow.Persistence.Postgres.EntityFramework.Models;

namespace ProductsFlow.Persistence.Postgres.EventSourcing;

/// <summary>
/// Добавляет неизменяемые события через EF Core с атомарной проверкой версии потока и savepoint пакета.
/// </summary>
/// <typeparam name="TContext">Контекст сервиса с подключёнными конфигурациями общих таблиц event store.</typeparam>
/// <param name="context">Scoped-контекст текущей транзакции; параллельное использование не допускается.</param>
public sealed class PostgresEventStore<TContext>(TContext context) : IEventStore where TContext : DbContext
{
    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Идентификатор или вид агрегата недопустим.</exception>
    /// <exception cref="InvalidOperationException">Запрошена блокировка без активной транзакции.</exception>
    /// <exception cref="InvalidDataException">История содержит пропуск или не соответствует версии потока.</exception>
    public async Task<EventStream?> ReadAsync(EventStreamId stream, bool forUpdate = false,
        CancellationToken cancellationToken = default)
    {
        ValidateStream(stream);
        IQueryable<EventStreamRow> query = context.Set<EventStreamRow>().AsNoTracking()
            .Where(row => row.AggregateType == stream.AggregateType && row.AggregateId == stream.AggregateId);
        if (forUpdate)
        {
            RequireTransaction();
            query = query.ForUpdate();
        }

        var head = await query.SingleOrDefaultAsync(cancellationToken);
        if (head is null)
        {
            return null;
        }

        // Ограничение версией head даёт согласованный префикс даже при последующем append другой транзакцией.
        var rows = await context.Set<StoredEventRow>().AsNoTracking()
            .Where(row => row.AggregateType == stream.AggregateType && row.AggregateId == stream.AggregateId &&
                          row.Version <= head.Version)
            .OrderBy(row => row.Version).ToArrayAsync(cancellationToken);
        if (head.Version < 1 || rows.LongLength != head.Version ||
            rows.Where((row, index) => row.Version != index + 1L).Any())
        {
            throw new InvalidDataException("Event stream has missing or invalid versions.");
        }

        var history = rows.Select(row => new RecordedEvent(row.Version,
                new PendingEvent(row.EventId, row.EventType, row.Data, row.OccurredAt, row.ActorId, row.TraceContext)))
            .ToArray();
        return new EventStream(stream, head.Version, Array.AsReadOnly(history));
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> или <paramref name="events"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Поток, события или их JSON-данные недопустимы.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="expectedVersion"/> отрицателен.</exception>
    /// <exception cref="OverflowException">Новая версия потока не помещается в <see cref="long"/>.</exception>
    /// <exception cref="InvalidOperationException">Транзакция отсутствует либо контекст содержит посторонние ожидающие изменения.</exception>
    public async Task<Result<long, DomainError>> AppendAsync(EventStreamId stream, long expectedVersion,
        IReadOnlyList<PendingEvent> events, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateStream(stream);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedVersion);
        var batch = events.ToArray();
        ValidateBatch(batch);
        RequireTransaction();
        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Append requires a context without other pending changes.");
        }

        var nextVersion = checked(expectedVersion + batch.Length);
        try
        {
            return await PostgresAtomic.ExecuteAsync(context, async () =>
            {
                bool claimed;
                if (expectedVersion == 0)
                {
                    claimed = await PostgresInsert.TryAddAsync(context, new EventStreamRow
                    {
                        AggregateType = stream.AggregateType, AggregateId = stream.AggregateId, Version = nextVersion
                    }, "event_streams_pkey", cancellationToken);
                }
                else
                {
                    claimed = await context.Set<EventStreamRow>().Where(row => row.AggregateType == stream.AggregateType
                                                                               && row.AggregateId ==
                                                                               stream.AggregateId &&
                                                                               row.Version == expectedVersion)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Version, nextVersion),
                            cancellationToken) == 1;
                }

                if (!claimed)
                {
                    return Result.Failure<long, DomainError>(EventStoreErrors.VersionConflict());
                }

                context.Set<StoredEventRow>().AddRange(batch.Select((value, index) => new StoredEventRow
                {
                    AggregateType = stream.AggregateType, AggregateId = stream.AggregateId,
                    Version = expectedVersion + index + 1,
                    EventId = value.EventId, EventType = value.EventType, Data = value.Data,
                    OccurredAt = value.OccurredAt.ToUniversalTime(), ActorId = value.ActorId,
                    TraceContext = value.TraceContext
                }));
                await context.SaveChangesAsync(cancellationToken);
                return Result.Success<long, DomainError>(nextVersion);
            }, cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
                                                  {
                                                      SqlState: PostgresErrorCodes.UniqueViolation,
                                                      ConstraintName: "event_store_events_event_id_key"
                                                  })
        {
            return Result.Failure<long, DomainError>(EventStoreErrors.EventAlreadyRecorded());
        }
        finally
        {
            foreach (var entry in context.ChangeTracker.Entries()
                         .Where(entry => entry.Entity is EventStreamRow or StoredEventRow).ToArray())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    /// <summary>
    /// Возвращает запрос идентификаторов потоков для восстановления проекций и служебной обработки истории.
    /// </summary>
    /// <param name="aggregateType">Стабильное имя вида агрегата.</param>
    /// <returns>Запрос без выполнения, использующий текущий контекст EF Core.</returns>
    public IQueryable<Guid> QueryStreamIds(string aggregateType) => context.Set<EventStreamRow>().AsNoTracking()
        .Where(row => row.AggregateType == aggregateType).Select(row => row.AggregateId);

    /// <summary>
    /// Строит EF-запрос кандидатов, для которых ещё нет потока, для пакетного импорта старых данных.
    /// </summary>
    /// <param name="candidateIds">Запрос идентификаторов из того же контекста EF Core.</param>
    /// <param name="aggregateType">Стабильное имя вида агрегата.</param>
    /// <returns>Композиционный запрос без выполнения; перечисление выполняет вызывающая сторона.</returns>
    public IQueryable<Guid> FindMissingStreams(IQueryable<Guid> candidateIds, string aggregateType) =>
        candidateIds.Where(id =>
            !context.Set<EventStreamRow>().Any(row => row.AggregateType == aggregateType && row.AggregateId == id));

    private void RequireTransaction()
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Event store writes and locks require an active transaction.");
        }
    }

    private void ValidateStream(EventStreamId stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (string.IsNullOrWhiteSpace(stream.AggregateType) || stream.AggregateType.Length > 200 ||
            stream.AggregateId == Guid.Empty)
        {
            throw new ArgumentException("An aggregate type and a nonempty identifier are required.", nameof(stream));
        }
    }

    private void ValidateBatch(PendingEvent[] batch)
    {
        if (batch.Length == 0 || batch.Any(value => value is null || value.EventId == Guid.Empty
                                                                  || string.IsNullOrWhiteSpace(value.EventType) ||
                                                                  value.EventType.Length > 200)
                              || batch.Select(value => value.EventId).Distinct().Count() != batch.Length)
        {
            throw new ArgumentException("A nonempty ordered batch of uniquely identified events is required.",
                nameof(batch));
        }

        foreach (var value in batch)
        {
            try
            {
                using var document = JsonDocument.Parse(value.Data);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new ArgumentException("Event data must be a JSON object.", nameof(batch));
                }
            }
            catch (JsonException)
            {
                throw new ArgumentException("Event data must be a JSON object.", nameof(batch));
            }
        }
    }
}
