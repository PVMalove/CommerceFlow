using System.Data;
using System.Diagnostics;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Domain.Snapshots;
using ProductsFlow.Support.Domain.Specifications;
using ProductsFlow.Support.Domain.ValueObjects;
using ProductsFlow.Support.Infrastructure.Messaging;
using ProductsFlow.Support.Infrastructure.Persistence;

namespace ProductsFlow.Support.Infrastructure.Tickets;

internal sealed class PostgresSupportTicketStore : ISupportTicketStore
{
    private readonly SupportDbContext database;
    private readonly SupportTicketQueue queue;
    private readonly ITransactionalEventOutbox outbox;
    private readonly SupportReadOnlyDbContextFactory? readOnlyFactory;

    public PostgresSupportTicketStore(SupportDbContext database, SupportTicketQueue queue,
        ITransactionalEventOutbox outbox, SupportReadOnlyDbContextFactory? readOnlyFactory = null)
    {
        this.database = database;
        this.queue = queue;
        this.outbox = outbox;
        this.readOnlyFactory = readOnlyFactory;
    }

    public async Task<IReadOnlyList<SupportTicketView>> ReadBoardAsync(SupportActor actor,
        CancellationToken cancellationToken)
    {
        SupportDbContext? replicaContext = null;
        try
        {
            var source = ResolveReadContext(out replicaContext);
            var query = source.Tickets.AsNoTracking();
            if (!actor.IsOperator)
            {
                query = query.Where(row => row.AuthorId == actor.Id);
            }

            var result = new List<SupportTicketView>();
            foreach (var status in Enum.GetValues<TicketStatus>())
            {
                var column = await query.Where(row => row.Status == status)
                    .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
                    .Take(30).ToListAsync(cancellationToken);
                result.AddRange(column.Select(row => SupportTicketView.From(row.Restore(), row.Version)));
            }

            return result;
        }
        finally
        {
            if (replicaContext is not null)
            {
                await replicaContext.DisposeAsync();
            }
        }
    }

    public async Task<TicketHistoryPage<SupportTicketView>> ReadHistoryAsync(Guid? authorId, TicketPageRequest page,
        CancellationToken cancellationToken)
    {
        SupportDbContext? replicaContext = null;
        try
        {
            var source = ResolveReadContext(out replicaContext);
            var query = source.Tickets.AsNoTracking();
            if (authorId is { } owner)
            {
                query = query.Where(row => row.AuthorId == owner);
            }

            var range = query;
            if (page.After is { } after)
            {
                range = range.Where(row => row.CreatedAt < after.CreatedAt ||
                                           row.CreatedAt == after.CreatedAt && row.Id.CompareTo(after.Id) < 0);
            }
            else if (page.Before is { } before)
            {
                range = range.Where(row => row.CreatedAt > before.CreatedAt ||
                                           row.CreatedAt == before.CreatedAt && row.Id.CompareTo(before.Id) > 0);
            }

            var rows = page.Before is null
                ? await range.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
                    .Take(page.Limit).ToListAsync(cancellationToken)
                : await range.OrderBy(row => row.CreatedAt).ThenBy(row => row.Id)
                    .Take(page.Limit).ToListAsync(cancellationToken);

            if (page.Before is not null)
            {
                rows.Reverse();
            }

            var items = rows.Select(row => SupportTicketView.From(row.Restore(), row.Version)).ToArray();
            if (rows.Count == 0)
            {
                return new TicketHistoryPage<SupportTicketView>(items, null, null);
            }

            var first = rows[0];
            var last = rows[^1];
            var hasNext = await query.AnyAsync(row => row.CreatedAt < last.CreatedAt ||
                                                      row.CreatedAt == last.CreatedAt && row.Id.CompareTo(last.Id) < 0,
                cancellationToken);
            var hasPrevious = await query.AnyAsync(row => row.CreatedAt > first.CreatedAt ||
                                                          row.CreatedAt == first.CreatedAt &&
                                                          row.Id.CompareTo(first.Id) > 0, cancellationToken);

            return new TicketHistoryPage<SupportTicketView>(items,
                hasNext ? new Cursor(last.CreatedAt, last.Id) : null,
                hasPrevious ? new Cursor(first.CreatedAt, first.Id) : null);
        }
        finally
        {
            if (replicaContext is not null)
            {
                await replicaContext.DisposeAsync();
            }
        }
    }

    public async Task<TicketDetail?> ReadAsync(Guid id, SupportActor actor, TicketPageRequest page,
        CancellationToken cancellationToken)
    {
        SupportDbContext? replicaContext = null;
        try
        {
            var source = ResolveReadContext(out replicaContext);
            var row = await source.Tickets.AsNoTracking().SingleOrDefaultAsync(
                ticket => ticket.Id == id && (actor.IsOperator || ticket.AuthorId == actor.Id), cancellationToken);
            return row is null ? null : Detail(row.Restore(), row.Version, page);
        }
        finally
        {
            if (replicaContext is not null)
            {
                await replicaContext.DisposeAsync();
            }
        }
    }

    private SupportDbContext ResolveReadContext(out SupportDbContext? ownedReplicaContext)
    {
        if (this.readOnlyFactory?.UsesDedicatedReplica == true)
        {
            ownedReplicaContext = this.readOnlyFactory.CreateReadOnlyContext();
            return ownedReplicaContext;
        }

        ownedReplicaContext = null;
        return this.database;
    }

    public async Task<Result<TicketDetail, DomainError>> CreateAsync(Ticket ticket,
        CancellationToken cancellationToken)
    {
        await using var transaction = await this.database.Database.BeginTransactionAsync(IsolationLevel.Serializable,
            cancellationToken);
        if (await this.database.DeletedUsers.AnyAsync(row => row.Id == ticket.AuthorId, cancellationToken))
        {
            return Result.Failure<TicketDetail, DomainError>(SupportTicketErrors.Forbidden());
        }

        var row = SupportTicketRow.Create(ticket);
        this.database.Tickets.Add(row);
        try
        {
            await SaveAsync(ticket, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Result.Success<TicketDetail, DomainError>(Detail(ticket, row.Version, new TicketPageRequest(20)));
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.SerializationFailure)
        {
            return Result.Failure<TicketDetail, DomainError>(SupportTicketErrors.VersionConflict());
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
                                                  {
                                                      SqlState: PostgresErrorCodes.SerializationFailure
                                                  })
        {
            return Result.Failure<TicketDetail, DomainError>(SupportTicketErrors.VersionConflict());
        }
    }

    public async Task<Result<SupportTicketView, DomainError>> ChangeAsync(Guid id, SupportActor actor, int? version,
        Func<Ticket, UnitResult<DomainError>> change, CancellationToken cancellationToken)
    {
        await using var transaction = await this.database.Database.BeginTransactionAsync(IsolationLevel.Serializable,
            cancellationToken);
        if (await this.database.DeletedUsers.AnyAsync(row => row.Id == actor.Id, cancellationToken))
        {
            return Result.Failure<SupportTicketView, DomainError>(SupportTicketErrors.Forbidden());
        }

        var row = await this.database.Tickets.SingleOrDefaultAsync(
            ticket => ticket.Id == id && (actor.IsOperator || ticket.AuthorId == actor.Id), cancellationToken);
        if (row is null)
        {
            return Result.Failure<SupportTicketView, DomainError>(SupportTicketErrors.NotFound());
        }

        if (version is { } expected && row.Version != expected)
        {
            return Result.Failure<SupportTicketView, DomainError>(SupportTicketErrors.VersionConflict());
        }

        var ticket = row.Restore();
        var result = change(ticket);
        if (result.IsFailure)
        {
            return Result.Failure<SupportTicketView, DomainError>(result.Error);
        }

        row.Update(ticket);
        try
        {
            await SaveAsync(ticket, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is DbUpdateConcurrencyException
                                              or PostgresException { SqlState: PostgresErrorCodes.SerializationFailure }
                                              or DbUpdateException
                                              {
                                                  InnerException: PostgresException
                                                  {
                                                      SqlState: PostgresErrorCodes.SerializationFailure
                                                  }
                                              })
        {
            return Result.Failure<SupportTicketView, DomainError>(SupportTicketErrors.VersionConflict());
        }

        return Result.Success<SupportTicketView, DomainError>(SupportTicketView.From(ticket, row.Version));
    }

    private async Task SaveAsync(Ticket ticket, CancellationToken cancellationToken)
    {
        await this.queue.BoardChangedAsync(cancellationToken);
        await this.database.SaveChangesAsync(cancellationToken);
        await this.outbox.AppendAsync(ticket.PullEvents(), Activity.Current?.Id, cancellationToken);
    }

    private static TicketDetail Detail(Ticket ticket, int version, TicketPageRequest page)
    {
        var ordered = ticket.Snapshot().Messages.OrderBy(message => message.CreatedAt).ThenBy(message => message.Id)
            .ToArray();
        var offset = 0;
        var count = Math.Min(page.Limit, ordered.Length);
        if (page.After is { } after)
        {
            offset = Array.FindIndex(ordered, message => Compare(message, after) > 0);
            if (offset < 0)
            {
                offset = ordered.Length;
            }

            count = Math.Min(page.Limit, ordered.Length - offset);
        }
        else if (page.Before is { } before)
        {
            var boundary = Array.FindIndex(ordered, message => Compare(message, before) >= 0);
            if (boundary < 0)
            {
                boundary = ordered.Length;
            }

            offset = Math.Max(0, boundary - page.Limit);
            count = boundary - offset;
        }

        var items = ordered.AsSpan(offset, count).ToArray();
        var previous = count > 0 && offset > 0 ? new Cursor(items[0].CreatedAt, items[0].Id) : null;
        var next = count > 0 && offset + count < ordered.Length ? new Cursor(items[^1].CreatedAt, items[^1].Id) : null;
        return new TicketDetail(SupportTicketView.From(ticket, version),
            new TicketHistoryPage<TicketMessageState>(items, next, previous));
    }

    private static int Compare(TicketMessageState message, Cursor cursor)
    {
        var time = message.CreatedAt.CompareTo(cursor.CreatedAt);
        return time == 0 ? message.Id.CompareTo(cursor.Id) : time;
    }
}
