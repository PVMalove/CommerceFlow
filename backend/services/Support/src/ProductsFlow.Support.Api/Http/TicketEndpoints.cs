using System.Text.Json.Serialization;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Api.Authentication;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Api.Http;

internal static class TicketEndpoints
{
    public static void Map(RouteGroupBuilder routes, bool compatible)
    {
        routes.MapGet("", (HttpContext context, ReadSupportTickets handler, CancellationToken ct) =>
            HistoryAsync(context, handler, false, ct));
        routes.MapGet("/admin", (HttpContext context, ReadSupportTickets handler, CancellationToken ct) =>
            HistoryAsync(context, handler, true, ct));
        routes.MapGet("/{id:guid}", (HttpContext context, Guid id, ReadSupportTickets handler, CancellationToken ct) =>
            DetailAsync(context, id, handler, false, ct));
        routes.MapGet("/admin/{id:guid}",
            (HttpContext context, Guid id, ReadSupportTickets handler, CancellationToken ct) =>
                DetailAsync(context, id, handler, true, ct));
        routes.MapPost("/{id:guid}/messages", AddAsync);
        routes.MapPatch("/{id:guid}/messages/{messageId:guid}", EditAsync);
        routes.MapDelete("/{id:guid}/messages/{messageId:guid}", DeleteAsync);

        if (compatible)
        {
            routes.MapPost("", CreateAsync);
            routes.MapPatch("/{id:guid}/status", StatusAsync);
        }
    }

    private static async Task<IResult> HistoryAsync(HttpContext context, ReadSupportTickets handler, bool all,
        CancellationToken cancellationToken)
    {
        var (page, error) = TicketCursor.Parse(context.Request);
        if (error is not null)
        {
            return error;
        }

        var result = await handler.HistoryAsync(SupportAccessFilter.Current(context), all, page!, cancellationToken);
        return result.IsSuccess ? TicketResponses.History(result.Value) : TicketResponses.Error(result.Error);
    }

    private static async Task<IResult> DetailAsync(HttpContext context, Guid id, ReadSupportTickets handler,
        bool requireOperator, CancellationToken cancellationToken)
    {
        var (page, error) = TicketCursor.Parse(context.Request);
        if (error is not null)
        {
            return error;
        }

        var result = await handler.DetailAsync(id, SupportAccessFilter.Current(context), requireOperator, page!,
            cancellationToken);
        return result.IsSuccess ? TicketResponses.Detail(result.Value) : TicketResponses.Error(result.Error);
    }

    private static async Task<IResult> CreateAsync(HttpContext context, CreateTicket request,
        ChangeSupportTicket handler, CancellationToken cancellationToken)
    {
        var result = await handler.CreateAsync(SupportAccessFilter.Current(context), request.Subject ?? "",
            request.FirstMessage ?? "", cancellationToken);
        return result.IsSuccess ? TicketResponses.Detail(result.Value, 201) : TicketResponses.Error(result.Error);
    }

    private static async Task<IResult> AddAsync(HttpContext context, Guid id, MessageBody request,
        ChangeSupportTicket handler, CancellationToken cancellationToken)
    {
        var result = await handler.AddAsync(id, SupportAccessFilter.Current(context), request.Body ?? "",
            cancellationToken);
        return result.IsSuccess ? TicketResponses.Mutation(result.Value, 201) : TicketResponses.Error(result.Error);
    }

    private static async Task<IResult> EditAsync(HttpContext context, Guid id, Guid messageId, MessageBody request,
        ChangeSupportTicket handler, CancellationToken cancellationToken)
    {
        var result = await handler.EditAsync(id, messageId, SupportAccessFilter.Current(context), request.Body ?? "",
            cancellationToken);
        return result.IsSuccess ? TicketResponses.Mutation(result.Value) : TicketResponses.Error(result.Error);
    }

    private static async Task<IResult> DeleteAsync(HttpContext context, Guid id, Guid messageId,
        ChangeSupportTicket handler, CancellationToken cancellationToken)
    {
        var result = await handler.DeleteAsync(id, messageId, SupportAccessFilter.Current(context), cancellationToken);
        return result.IsSuccess
            ? Results.Ok(new { data = (object?)null, meta = (object?)null })
            : TicketResponses.Error(result.Error);
    }

    private static async Task<IResult> StatusAsync(HttpContext context, Guid id, ChangeStatus request,
        ChangeSupportTicket handler, CancellationToken cancellationToken)
    {
        TicketStatus? status = request.Status switch
        {
            "OPEN" => TicketStatus.Open,
            "IN_PROGRESS" => TicketStatus.InProgress,
            "RESOLVED" => TicketStatus.Resolved,
            "CLOSED" => TicketStatus.Closed,
            _ => null
        };
        if (status is null)
        {
            return TicketResponses.Error(DomainError.Validation("invalid_status", "Недопустимый статус", "status"));
        }

        var result = await handler.StatusAsync(id, SupportAccessFilter.Current(context), status.Value,
            request.ExpectedVersion,
            cancellationToken);
        return result.IsSuccess ? TicketResponses.Mutation(result.Value) : TicketResponses.Error(result.Error);
    }

    private sealed record CreateTicket(
        string? Subject,
        [property: JsonPropertyName("first_message")]
        string? FirstMessage);

    private sealed record MessageBody(string? Body);

    private sealed record ChangeStatus(
        string? Status,
        [property: JsonPropertyName("expected_version")]
        int? ExpectedVersion);
}
