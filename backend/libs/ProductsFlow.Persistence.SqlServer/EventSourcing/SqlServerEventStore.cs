using System.Text.Json;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.EventSourcing;
using ProductsFlow.Persistence.SqlServer.EntityFramework;
using ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

namespace ProductsFlow.Persistence.SqlServer.EventSourcing;

/// <summary>
/// Реализация <see cref="IEventStore"/> для MS SQL Server с пессимистичной блокировкой заголовка потока
/// через <c>WITH (UPDLOCK, ROWLOCK)</c>, оптимистичной проверкой <c>ExpectedVersion</c> и обработкой кодов <c>2601</c>/<c>2627</c>.
/// </summary>
/// <typeparam name="TContext">Контекст сервиса с подключёнными конфигурациями таблиц SQL Server event store.</typeparam>
/// <param name="context">Контекст текущей транзакции (не потокобезопасен).</param>
public sealed class SqlServerEventStore<TContext>(TContext context) : IEventStore
    where TContext : DbContext
{
    /// <inheritdoc />
    public async Task<EventStream?> ReadAsync(
        EventStreamId stream,
        bool forUpdate = false,
        CancellationToken cancellationToken = default)
    {
        ValidateStream(stream);

        SqlServerEventStreamRow? head;
        if (forUpdate)
        {
            RequireTransaction();
            head = await context.Set<SqlServerEventStreamRow>()
                .FromSqlInterpolated(
                    $"""
                     SELECT aggregate_type, aggregate_id, version
                     FROM dbo.event_streams WITH (UPDLOCK, ROWLOCK)
                     WHERE aggregate_type = {stream.AggregateType} AND aggregate_id = {stream.AggregateId}
                     """)
                .AsNoTracking()
                .SingleOrDefaultAsync(cancellationToken);
        }
        else
        {
            head = await context.Set<SqlServerEventStreamRow>()
                .AsNoTracking()
                .Where(row => row.AggregateType == stream.AggregateType && row.AggregateId == stream.AggregateId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (head is null)
        {
            return null;
        }

        var rows = await context.Set<SqlServerStoredEventRow>()
            .AsNoTracking()
            .Where(row => row.AggregateType == stream.AggregateType
                          && row.AggregateId == stream.AggregateId
                          && row.Version <= head.Version)
            .OrderBy(row => row.Version)
            .ToArrayAsync(cancellationToken);

        if (head.Version < 1 || rows.LongLength != head.Version)
        {
            throw new InvalidDataException("Event stream has missing or invalid versions.");
        }

        var history = new RecordedEvent[rows.Length];
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            if (row.Version != index + 1L)
            {
                throw new InvalidDataException("Event stream has missing or invalid versions.");
            }

            history[index] = new RecordedEvent(
                row.Version,
                new PendingEvent(row.EventId, row.EventType, row.Data, row.OccurredAt, row.ActorId, row.TraceContext));
        }

        return new EventStream(stream, head.Version, Array.AsReadOnly(history));
    }

    /// <inheritdoc />
    public async Task<Result<long, DomainError>> AppendAsync(
        EventStreamId stream,
        long expectedVersion,
        IReadOnlyList<PendingEvent> events,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateStream(stream);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedVersion);

        var batch = events as PendingEvent[] ?? events.ToArray();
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
            return await SqlServerAtomic.ExecuteAsync(
                context,
                async () =>
                {
                    bool claimed;
                    if (expectedVersion == 0)
                    {
                        claimed = await SqlServerInsert.TryAddAsync(
                            context,
                            new SqlServerEventStreamRow
                            {
                                AggregateType = stream.AggregateType,
                                AggregateId = stream.AggregateId,
                                Version = nextVersion
                            },
                            "PK_event_streams",
                            cancellationToken);
                    }
                    else
                    {
                        claimed = await context.Set<SqlServerEventStreamRow>()
                            .Where(row => row.AggregateType == stream.AggregateType
                                          && row.AggregateId == stream.AggregateId
                                          && row.Version == expectedVersion)
                            .ExecuteUpdateAsync(
                                setters => setters.SetProperty(row => row.Version, nextVersion),
                                cancellationToken) == 1;
                    }

                    if (!claimed)
                    {
                        return Result.Failure<long, DomainError>(EventStoreErrors.VersionConflict());
                    }

                    var storedRows = new SqlServerStoredEventRow[batch.Length];
                    for (var index = 0; index < batch.Length; index++)
                    {
                        var value = batch[index];
                        storedRows[index] = new SqlServerStoredEventRow
                        {
                            AggregateType = stream.AggregateType,
                            AggregateId = stream.AggregateId,
                            Version = expectedVersion + index + 1,
                            EventId = value.EventId,
                            EventType = value.EventType,
                            Data = value.Data,
                            OccurredAt = value.OccurredAt.ToUniversalTime(),
                            ActorId = value.ActorId,
                            TraceContext = value.TraceContext
                        };
                    }

                    context.Set<SqlServerStoredEventRow>().AddRange(storedRows);
                    await context.SaveChangesAsync(cancellationToken);
                    return Result.Success<long, DomainError>(nextVersion);
                },
                cancellationToken);
        }
        catch (DbUpdateException exception) when (SqlServerErrorHelper.IsUniqueViolation(
                                                      exception,
                                                      "UX_event_store_events_event_id"))
        {
            return Result.Failure<long, DomainError>(EventStoreErrors.EventAlreadyRecorded());
        }
        finally
        {
            foreach (var entry in context.ChangeTracker.Entries()
                         .Where(entry => entry.Entity is SqlServerEventStreamRow or SqlServerStoredEventRow)
                         .ToArray())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    private void RequireTransaction()
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Event store writes and locks require an active transaction.");
        }
    }

    private static void ValidateStream(EventStreamId stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (string.IsNullOrWhiteSpace(stream.AggregateType)
            || stream.AggregateType.Length > 200
            || stream.AggregateId == Guid.Empty)
        {
            throw new ArgumentException("An aggregate type and a nonempty identifier are required.", nameof(stream));
        }
    }

    private static void ValidateBatch(PendingEvent[] batch)
    {
        if (batch.Length == 0)
        {
            throw new ArgumentException("A nonempty ordered batch of uniquely identified events is required.",
                nameof(batch));
        }

        var seenEventIds = new HashSet<Guid>(batch.Length);
        for (var index = 0; index < batch.Length; index++)
        {
            var value = batch[index];
            if (value is null
                || value.EventId == Guid.Empty
                || string.IsNullOrWhiteSpace(value.EventType)
                || value.EventType.Length > 200
                || !seenEventIds.Add(value.EventId))
            {
                throw new ArgumentException("A nonempty ordered batch of uniquely identified events is required.",
                    nameof(batch));
            }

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
