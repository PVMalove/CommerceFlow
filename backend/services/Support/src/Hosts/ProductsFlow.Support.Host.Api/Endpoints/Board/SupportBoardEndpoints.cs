using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Support.Api.Authentication;
using ProductsFlow.Support.Api.Http;
using ProductsFlow.Support.Application.Telegram.Commands;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Application.Tickets.Queries;
using ProductsFlow.Support.Host.Api.Authentication;

namespace ProductsFlow.Support.Host.Api.Endpoints.Board;

/// <summary>
/// REPR-эндпоинт чтения доски обращений (<c>GET /api/v1/support/board</c>).
/// </summary>
public sealed class GetBoardEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/v1/support")
            .AddEndpointFilter<SupportAccessFilter>()
            .MapGet("/board", async (
                HttpContext context,
                IQueryHandler<GetSupportBoardQuery, IReadOnlyList<SupportTicketView>> handler,
                CancellationToken cancellationToken) =>
            {
                var actor = AuthenticatedSupportActor.From(context);
                var result = await handler.Handle(new GetSupportBoardQuery(actor.Value), cancellationToken);
                return result.IsSuccess ? Results.Ok(result.Value) : TicketResponses.Error(result.Error);
            });
    }
}

/// <summary>
/// REPR-эндпоинт WebSocket-потока обновлений доски операторов (<c>GET /api/v1/support/ws</c>).
/// </summary>
public sealed class BoardWebSocketEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/v1/support")
            .AddEndpointFilter<SupportAccessFilter>()
            .MapGet("/ws", async (HttpContext context, SupportRealtime realtime) =>
                await realtime.HandleAsync(context));
    }
}

/// <summary>
/// REPR-эндпоинт выдачи одноразового кода привязки Telegram (<c>POST /api/v1/support/telegram/grants</c>).
/// </summary>
public sealed class IssueTelegramGrantEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/v1/support")
            .AddEndpointFilter<SupportAccessFilter>()
            .MapPost("/telegram/grants", async (
                HttpContext context,
                ICommandHandler<IssueTelegramGrantCommand, string> handler,
                CancellationToken cancellationToken) =>
            {
                var actor = AuthenticatedSupportActor.From(context);
                var result = await handler.Handle(new IssueTelegramGrantCommand(actor.Value.Id), cancellationToken);
                return result.IsSuccess
                    ? Results.Ok(new { code = result.Value })
                    : Results.StatusCode(StatusCodes.Status403Forbidden);
            });
    }
}
