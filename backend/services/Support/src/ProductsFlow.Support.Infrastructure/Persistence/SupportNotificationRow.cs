namespace ProductsFlow.Support.Infrastructure.Persistence;

internal sealed class SupportNotificationRow
{
    public Guid IntakeId
    {
        get;
        init;
    }

    public Guid AuthorId
    {
        get;
        init;
    }

    public long ChatId
    {
        get;
        init;
    }

    public Guid? TicketId
    {
        get;
        init;
    }

    public int Attempts
    {
        get;
        set;
    }

    public DateTimeOffset AvailableAt
    {
        get;
        set;
    }

    public Guid? LeaseId
    {
        get;
        set;
    }

    public DateTimeOffset? SentAt
    {
        get;
        set;
    }
}
