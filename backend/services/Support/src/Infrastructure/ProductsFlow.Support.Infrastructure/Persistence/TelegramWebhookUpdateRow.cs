namespace ProductsFlow.Support.Infrastructure.Persistence;

internal sealed class TelegramWebhookUpdateRow
{
    public long UpdateId
    {
        get;
        init;
    }

    public required string Payload
    {
        get;
        init;
    }

    public DateTimeOffset ReceivedAt
    {
        get;
        init;
    }

    public DateTimeOffset? ProcessedAt
    {
        get;
        set;
    }

    public Guid? LeaseId
    {
        get;
        set;
    }

    public DateTimeOffset AvailableAt
    {
        get;
        set;
    }

    public int Attempts
    {
        get;
        set;
    }
}
