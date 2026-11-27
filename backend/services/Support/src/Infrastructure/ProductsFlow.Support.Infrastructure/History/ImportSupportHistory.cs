using System.Data;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Domain.Snapshots;
using ProductsFlow.Support.Domain.ValueObjects;
using ProductsFlow.Support.Infrastructure.Persistence;

namespace ProductsFlow.Support.Infrastructure.History;

internal sealed class ImportSupportHistory
{
    private readonly LegacySupportDbContext source;
    private readonly SupportDbContext destination;
    private readonly TimeProvider clock;

    public ImportSupportHistory(LegacySupportDbContext source, SupportDbContext destination, TimeProvider? clock = null)
    {
        this.source = source;
        this.destination = destination;
        this.clock = clock ?? TimeProvider.System;
    }

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        await using var snapshot = await this.source.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead,
            cancellationToken);
        var imported = 0;
        Guid? cursor = null;

        while (true)
        {
            var query = this.source.Tickets.AsNoTracking();
            if (cursor is { } id)
            {
                query = query.Where(ticket => ticket.Id.CompareTo(id) > 0);
            }

            var tickets = await query.OrderBy(ticket => ticket.Id).Take(100).ToListAsync(cancellationToken);
            if (tickets.Count == 0)
            {
                return imported;
            }

            imported += await ImportBatchAsync(tickets, cancellationToken);
            cursor = tickets[^1].Id;
        }
    }

    private async Task<int> ImportBatchAsync(List<LegacyTicket> tickets, CancellationToken cancellationToken)
    {
        var ids = tickets.Select(row => row.Id).ToArray();
        var messages = await this.source.Messages.AsNoTracking().Where(message => ids.Contains(message.TicketId))
            .OrderBy(message => message.CreatedAt).ThenBy(message => message.Id).ToListAsync(cancellationToken);
        var byTicket = messages.ToLookup(message => message.TicketId);
        var authors = tickets.Select(ticket => ticket.AuthorId).Concat(messages.Select(message => message.AuthorId))
            .OfType<Guid>().Distinct().ToArray();

        await using var transaction = await this.destination.Database.BeginTransactionAsync(IsolationLevel.Serializable,
            cancellationToken);
        var existing = await this.destination.Tickets.Where(row => ids.Contains(row.Id)).Select(row => row.Id)
            .ToHashSetAsync(cancellationToken);
        var deleted = await this.destination.DeletedUsers.Where(row => authors.Contains(row.Id)).Select(row => row.Id)
            .ToHashSetAsync(cancellationToken);

        var count = 0;
        foreach (var row in tickets.Where(ticket => !existing.Contains(ticket.Id)))
        {
            var thread = byTicket[row.Id].ToList();
            if (row.AuthorId is { } owner && thread.Count > 0 && thread[0].AuthorId != owner)
            {
                var first = thread.FindIndex(message => message.AuthorId == owner && !message.IsSystem);
                if (first > 0)
                {
                    var original = thread[first];
                    thread.RemoveAt(first);
                    thread.Insert(0, original);
                }
            }

            var status = row.Status switch
            {
                "OPEN" => TicketStatus.Open,
                "IN_PROGRESS" => TicketStatus.InProgress,
                "RESOLVED" => TicketStatus.Resolved,
                "CLOSED" => TicketStatus.Closed,
                _ => throw new InvalidDataException("The source contains an unsupported ticket status.")
            };
            var aggregate = Ticket.Reconstitute(new TicketState(row.Id, row.AuthorId, row.Subject, status, thread,
                row.CreatedAt));

            foreach (var author in thread.Select(message => message.AuthorId).Append(row.AuthorId).OfType<Guid>()
                         .Distinct().Where(deleted.Contains))
            {
                aggregate.AnonymizeDeletedUser(author, this.clock.GetUtcNow());
            }

            this.destination.Tickets.Add(SupportTicketRow.Create(aggregate));
            count++;
        }

        await this.destination.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        this.destination.ChangeTracker.Clear();
        return count;
    }
}
