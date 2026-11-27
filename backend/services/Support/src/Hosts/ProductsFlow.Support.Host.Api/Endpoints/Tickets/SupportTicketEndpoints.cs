using System.Text.Json.Serialization;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Support.Api.Authentication;
using ProductsFlow.Support.Api.Http;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Application.Tickets.Commands;
using ProductsFlow.Support.Application.Tickets.Queries;
using ProductsFlow.Support.Domain.ValueObjects;
using ProductsFlow.Support.Host.Api.Authentication;

namespace ProductsFlow.Support.Host.Api.Endpoints.Tickets;

/// <summary>
/// REPR-эндпоинты курсорной истории обращений (<c>/api/v1/support/tickets</c>, <c>/api/v1/tickets</c> и <c>/admin</c>).
/// </summary>
public sealed class GetTicketsHistoryEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        foreach (var prefix in new[] { "/api/v1/support/tickets", "/api/v1/tickets" })
        {
            var group = app.MapGroup(prefix).AddEndpointFilter<SupportAccessFilter>();
            group.MapGet("", (
                    HttpContext context,
                    IQueryHandler<GetSupportHistoryQuery, TicketHistoryPage<SupportTicketView>> handler,
                    CancellationToken cancellationToken) =>
                ExecuteHistoryAsync(context, all: false, handler, cancellationToken));

            group.MapGet("/admin", (
                    HttpContext context,
                    IQueryHandler<GetSupportHistoryQuery, TicketHistoryPage<SupportTicketView>> handler,
                    CancellationToken cancellationToken) =>
                ExecuteHistoryAsync(context, all: true, handler, cancellationToken));
        }
    }

    private static async Task<IResult> ExecuteHistoryAsync(
        HttpContext context,
        bool all,
        IQueryHandler<GetSupportHistoryQuery, TicketHistoryPage<SupportTicketView>> handler,
        CancellationToken cancellationToken)
    {
        var (page, error) = TicketCursor.Parse(context.Request);
        if (error is not null)
        {
            return error;
        }

        var actor = AuthenticatedSupportActor.From(context);
        var result = await handler.Handle(new GetSupportHistoryQuery(actor.Value, all, page!), cancellationToken);
        return result.IsSuccess ? TicketResponses.History(result.Value) : TicketResponses.Error(result.Error);
    }
}

/// <summary>
/// REPR-эндпоинты детальной карточки обращения (<c>GET /{id:guid}</c> и <c>/admin/{id:guid}</c>).
/// </summary>
public sealed class GetTicketDetailEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        foreach (var prefix in new[] { "/api/v1/support/tickets", "/api/v1/tickets" })
        {
            var group = app.MapGroup(prefix).AddEndpointFilter<SupportAccessFilter>();
            group.MapGet("/{id:guid}", (
                    HttpContext context,
                    Guid id,
                    IQueryHandler<GetTicketDetailQuery, TicketDetail> handler,
                    CancellationToken cancellationToken) =>
                ExecuteDetailAsync(context, id, requireOperator: false, handler, cancellationToken));

            group.MapGet("/admin/{id:guid}", (
                    HttpContext context,
                    Guid id,
                    IQueryHandler<GetTicketDetailQuery, TicketDetail> handler,
                    CancellationToken cancellationToken) =>
                ExecuteDetailAsync(context, id, requireOperator: true, handler, cancellationToken));
        }
    }

    private static async Task<IResult> ExecuteDetailAsync(
        HttpContext context,
        Guid id,
        bool requireOperator,
        IQueryHandler<GetTicketDetailQuery, TicketDetail> handler,
        CancellationToken cancellationToken)
    {
        var (page, error) = TicketCursor.Parse(context.Request);
        if (error is not null)
        {
            return error;
        }

        var actor = AuthenticatedSupportActor.From(context);
        var result = await handler.Handle(new GetTicketDetailQuery(id, actor.Value, requireOperator, page!), cancellationToken);
        return result.IsSuccess ? TicketResponses.Detail(result.Value) : TicketResponses.Error(result.Error);
    }
}

/// <summary>
/// REPR-эндпоинт прямого создания обращения (<c>POST /api/v1/tickets</c>).
/// </summary>
public sealed class CreateTicketEndpoint : IEndpoint
{
    /// <summary>
    /// Тело запроса создания обращения.
    /// </summary>
    /// <param name="Subject">Тема обращения.</param>
    /// <param name="FirstMessage">Первое сообщение.</param>
    public sealed record Request(
        string? Subject,
        [property: JsonPropertyName("first_message")] string? FirstMessage);

    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/v1/tickets")
            .AddEndpointFilter<SupportAccessFilter>()
            .MapPost("", async (
                HttpContext context,
                Request request,
                ICommandHandler<CreateSupportTicketCommand, TicketDetail> handler,
                CancellationToken cancellationToken) =>
            {
                var actor = AuthenticatedSupportActor.From(context);
                var result = await handler.Handle(
                    new CreateSupportTicketCommand(actor.Value, request.Subject ?? string.Empty, request.FirstMessage ?? string.Empty),
                    cancellationToken);

                return result.IsSuccess ? TicketResponses.Detail(result.Value, StatusCodes.Status201Created) : TicketResponses.Error(result.Error);
            });
    }
}

/// <summary>
/// REPR-эндпоинт добавления сообщения в обращение (<c>POST .../tickets/{id:guid}/messages</c>).
/// </summary>
public sealed class AddTicketMessageEndpoint : IEndpoint
{
    /// <summary>
    /// Тело запроса сообщения.
    /// </summary>
    /// <param name="Body">Текст сообщения.</param>
    public sealed record Request(string? Body);

    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        foreach (var prefix in new[] { "/api/v1/support/tickets", "/api/v1/tickets" })
        {
            app.MapGroup(prefix)
                .AddEndpointFilter<SupportAccessFilter>()
                .MapPost("/{id:guid}/messages", async (
                    HttpContext context,
                    Guid id,
                    Request request,
                    ICommandHandler<AddTicketMessageCommand, SupportTicketView> handler,
                    CancellationToken cancellationToken) =>
                {
                    var actor = AuthenticatedSupportActor.From(context);
                    var result = await handler.Handle(
                        new AddTicketMessageCommand(id, actor.Value, request.Body ?? string.Empty),
                        cancellationToken);

                    return result.IsSuccess ? TicketResponses.Mutation(result.Value, StatusCodes.Status201Created) : TicketResponses.Error(result.Error);
                });
        }
    }
}

/// <summary>
/// REPR-эндпоинт редактирования сообщения (<c>PATCH .../tickets/{id:guid}/messages/{messageId:guid}</c>).
/// </summary>
public sealed class EditTicketMessageEndpoint : IEndpoint
{
    /// <summary>
    /// Тело запроса редактирования сообщения.
    /// </summary>
    /// <param name="Body">Новый текст сообщения.</param>
    public sealed record Request(string? Body);

    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        foreach (var prefix in new[] { "/api/v1/support/tickets", "/api/v1/tickets" })
        {
            app.MapGroup(prefix)
                .AddEndpointFilter<SupportAccessFilter>()
                .MapPatch("/{id:guid}/messages/{messageId:guid}", async (
                    HttpContext context,
                    Guid id,
                    Guid messageId,
                    Request request,
                    ICommandHandler<EditTicketMessageCommand, SupportTicketView> handler,
                    CancellationToken cancellationToken) =>
                {
                    var actor = AuthenticatedSupportActor.From(context);
                    var result = await handler.Handle(
                        new EditTicketMessageCommand(id, messageId, actor.Value, request.Body ?? string.Empty),
                        cancellationToken);

                    return result.IsSuccess ? TicketResponses.Mutation(result.Value) : TicketResponses.Error(result.Error);
                });
        }
    }
}

/// <summary>
/// REPR-эндпоинт мягкого удаления сообщения (<c>DELETE .../tickets/{id:guid}/messages/{messageId:guid}</c>).
/// </summary>
public sealed class DeleteTicketMessageEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        foreach (var prefix in new[] { "/api/v1/support/tickets", "/api/v1/tickets" })
        {
            app.MapGroup(prefix)
                .AddEndpointFilter<SupportAccessFilter>()
                .MapDelete("/{id:guid}/messages/{messageId:guid}", async (
                    HttpContext context,
                    Guid id,
                    Guid messageId,
                    ICommandHandler<DeleteTicketMessageCommand, SupportTicketView> handler,
                    CancellationToken cancellationToken) =>
                {
                    var actor = AuthenticatedSupportActor.From(context);
                    var result = await handler.Handle(
                        new DeleteTicketMessageCommand(id, messageId, actor.Value),
                        cancellationToken);

                    return result.IsSuccess
                        ? Results.Ok(new { data = (object?)null, meta = (object?)null })
                        : TicketResponses.Error(result.Error);
                });
        }
    }
}

/// <summary>
/// REPR-эндпоинт операторской смены статуса (<c>PATCH /api/v1/support/tickets/{id:guid}/status</c>
/// и совместимый <c>PATCH /api/v1/tickets/{id:guid}/status</c>).
/// </summary>
public sealed class ChangeTicketStatusEndpoint : IEndpoint
{
    /// <summary>
    /// Запрос смены статуса для веб-клиента Support.
    /// </summary>
    /// <param name="Status">Целевой статус.</param>
    /// <param name="ExpectedVersion">Ожидаемая версия строки обращения.</param>
    public sealed record SupportRequest(TicketStatus Status, int ExpectedVersion);

    /// <summary>
    /// Запрос смены статуса для совместимого маршрута <c>/api/v1/tickets</c>.
    /// </summary>
    /// <param name="Status">Строковый статус (<c>OPEN</c>, <c>IN_PROGRESS</c>, <c>RESOLVED</c>, <c>CLOSED</c>).</param>
    /// <param name="ExpectedVersion">Необязательная версия строки обращения.</param>
    public sealed record LegacyRequest(
        string? Status,
        [property: JsonPropertyName("expected_version")] int? ExpectedVersion);

    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/v1/support")
            .AddEndpointFilter<SupportAccessFilter>()
            .MapPatch("/tickets/{id:guid}/status", async (
                HttpContext context,
                Guid id,
                SupportRequest request,
                ICommandHandler<ChangeTicketStatusCommand, SupportTicketView> handler,
                CancellationToken cancellationToken) =>
            {
                if (request.ExpectedVersion < 1)
                {
                    return Results.BadRequest(new { code = "invalid_version" });
                }

                var actor = AuthenticatedSupportActor.From(context);
                var result = await handler.Handle(
                    new ChangeTicketStatusCommand(id, actor.Value, request.Status, request.ExpectedVersion),
                    cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : Results.Json(new { code = result.Error.Code }, statusCode: TicketResponses.ErrorStatus(result.Error));
            });

        app.MapGroup("/api/v1/tickets")
            .AddEndpointFilter<SupportAccessFilter>()
            .MapPatch("/{id:guid}/status", async (
                HttpContext context,
                Guid id,
                LegacyRequest request,
                ICommandHandler<ChangeTicketStatusCommand, SupportTicketView> handler,
                CancellationToken cancellationToken) =>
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

                var actor = AuthenticatedSupportActor.From(context);
                var result = await handler.Handle(
                    new ChangeTicketStatusCommand(id, actor.Value, status.Value, request.ExpectedVersion),
                    cancellationToken);

                return result.IsSuccess ? TicketResponses.Mutation(result.Value) : TicketResponses.Error(result.Error);
            });
    }
}
