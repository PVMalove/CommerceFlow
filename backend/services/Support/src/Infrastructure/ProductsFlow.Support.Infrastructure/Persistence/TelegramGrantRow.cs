namespace ProductsFlow.Support.Infrastructure.Persistence;

internal sealed class TelegramGrantRow
{
    public Guid AuthorId
    {
        get;
        init;
    }

    public required string CodeHash
    {
        get;
        init;
    }

    public DateTimeOffset ExpiresAt
    {
        get;
        init;
    }

    public long? ChatId
    {
        get;
        set;
    }
}
