namespace ProductsFlow.Support.Infrastructure.History;

internal sealed class LegacyTicket
{
    public Guid Id
    {
        get;
        init;
    }

    public Guid? AuthorId
    {
        get;
        init;
    }

    public string Subject
    {
        get;
        init;
    } = null!;

    public string Status
    {
        get;
        init;
    } = null!;

    public DateTimeOffset CreatedAt
    {
        get;
        init;
    }
}
