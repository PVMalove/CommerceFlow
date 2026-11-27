using System.Text.Json;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Domain.Snapshots;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Infrastructure.Persistence;

internal sealed class SupportTicketRow
{
    public Guid Id
    {
        get;
        private init;
    }

    public Guid? AuthorId
    {
        get;
        private set;
    }

    public string Subject
    {
        get;
        private init;
    } = null!;

    public DateTimeOffset CreatedAt
    {
        get;
        private init;
    }

    public TicketStatus Status
    {
        get;
        private set;
    }

    public int Version
    {
        get;
        private set;
    }

    public string State
    {
        get;
        private set;
    } = null!;

    public static SupportTicketRow Create(Ticket ticket)
    {
        var row = new SupportTicketRow
        {
            Id = ticket.Id,
            AuthorId = ticket.AuthorId,
            Subject = ticket.Subject,
            CreatedAt = ticket.CreatedAt
        };
        row.Update(ticket);
        return row;
    }

    public Ticket Restore()
    {
        return Ticket.Reconstitute(JsonSerializer.Deserialize<TicketState>(State)!);
    }

    public void Update(Ticket ticket)
    {
        State = JsonSerializer.Serialize(ticket.Snapshot());
        AuthorId = ticket.AuthorId;
        Status = ticket.Status;
        Version++;
    }
}
