using ProductsFlow.Support.Application.Intakes;

namespace ProductsFlow.Support.Infrastructure.Persistence;

internal sealed class SupportIntakeRow
{
    public Guid Id
    {
        get;
        init;
    }

    public Guid AuthorId
    {
        get;
        init;
    }

    public required string SourceKey
    {
        get;
        init;
    }

    public required string Subject
    {
        get;
        init;
    }

    public string? Text
    {
        get;
        set;
    }

    public string? AudioKey
    {
        get;
        set;
    }

    public long? TelegramChatId
    {
        get;
        init;
    }

    public IntakeStatus Status
    {
        get;
        set;
    }

    public int Attempts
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

    public DateTimeOffset CreatedAt
    {
        get;
        init;
    }

    public Guid? TicketId
    {
        get;
        set;
    }

    public string? FailureCode
    {
        get;
        set;
    }
}
