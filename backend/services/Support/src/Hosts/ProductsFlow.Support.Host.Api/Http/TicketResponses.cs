using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Domain.Snapshots;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Api.Http;

internal static class TicketResponses
{
    public static int ErrorStatus(DomainError error) => error.Type switch
    {
        ErrorType.NotFound => 404,
        ErrorType.Forbidden => 403,
        ErrorType.Conflict => 409,
        ErrorType.Validation => 422,
        _ => 500
    };

    public static IResult Error(DomainError error)
    {
        var details = error is DomainErrorList list
            ? list.Errors.Select(item => new { item.Code, message = item.Description, field = item.InvalidField })
            : null;
        return Results.Json(new
        {
            error = new { error.Code, message = error.Description, field = error.InvalidField, details }
        }, statusCode: ErrorStatus(error));
    }

    public static IResult PageError(int status, string code, string message)
    {
        return Results.Json(new { error = new { code, message } }, statusCode: status);
    }

    public static IResult History(TicketHistoryPage<SupportTicketView> page)
    {
        return Results.Ok(new { data = page.Items.Select(Card), meta = Meta(page) });
    }

    public static IResult Detail(TicketDetail detail, int status = 200)
    {
        var ticket = detail.Ticket;
        var data = new
        {
            ticket.Id, author_id = ticket.AuthorId, ticket.Subject, status = Status(ticket.Status),
            created_at = ticket.CreatedAt,
            messages = detail.Messages.Items.Select(Message)
        };
        return Results.Json(new { data, meta = Meta(detail.Messages) }, statusCode: status);
    }

    public static IResult Mutation(SupportTicketView ticket, int status = 200)
    {
        return Results.Json(new { data = Card(ticket), meta = (object?)null }, statusCode: status);
    }

    private static object Card(SupportTicketView ticket)
    {
        return new
        {
            ticket.Id, author_id = ticket.AuthorId, ticket.Subject, status = Status(ticket.Status),
            created_at = ticket.CreatedAt
        };
    }

    private static object Message(TicketMessageState message)
    {
        return new
        {
            message.Id, author_id = message.AuthorId, message.Body, created_at = message.CreatedAt,
            is_system = message.IsSystem, is_deleted = message.IsDeleted
        };
    }

    private static object Meta<T>(TicketHistoryPage<T> page)
    {
        return new
        {
            next_cursor = TicketCursor.Encode(page.Next), prev_cursor = TicketCursor.Encode(page.Previous),
            has_more = page.Next is not null, has_prev = page.Previous is not null
        };
    }

    private static string Status(TicketStatus status)
    {
        return status == TicketStatus.InProgress ? "IN_PROGRESS" : status.ToString().ToUpperInvariant();
    }
}
