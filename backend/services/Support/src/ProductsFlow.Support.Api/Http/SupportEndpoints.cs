using ProductsFlow.Support.Api.Authentication;
using ProductsFlow.Support.Application.Intakes;
using ProductsFlow.Support.Application.Telegram;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Api.Http;

internal static class SupportEndpoints
{
    public static void MapSupportEndpoints(this WebApplication app)
    {
        var routes = app.MapGroup("/api/v1/support").AddEndpointFilter<SupportAccessFilter>();
        routes.MapPost("/session", StartSession);
        routes.MapDelete("/session", (HttpContext context) =>
        {
            context.Response.Cookies.Delete(SupportCredentials.CookieName,
                new CookieOptions { Path = "/api/v1/support" });
            return Results.NoContent();
        });
        routes.MapGet("/session", (HttpContext context) => Results.Ok(SupportAccessFilter.Current(context)));
        routes.MapPost("/intakes/text", AcceptTextAsync);
        routes.MapPost("/intakes/voice", AcceptVoiceAsync);
        routes.MapGet("/intakes/{id:guid}", ReadIntakeAsync);
        routes.MapGet("/board", (HttpContext context, ReadSupportTickets board, CancellationToken cancellationToken) =>
            board.BoardAsync(SupportAccessFilter.Current(context), cancellationToken));
        routes.MapPatch("/tickets/{id:guid}/status", ChangeStatusAsync);
        routes.MapPost("/telegram/grants", IssueTelegramGrantAsync);
        TicketEndpoints.Map(routes.MapGroup("/tickets"), compatible: false);
        TicketEndpoints.Map(app.MapGroup("/api/v1/tickets").AddEndpointFilter<SupportAccessFilter>(), compatible: true);
        routes.MapGet("/ws",
            async (HttpContext context, SupportRealtime realtime) => await realtime.HandleAsync(context));
    }

    private static IResult StartSession(HttpContext context, IConfiguration configuration)
    {
        var token = SupportCredentials.ReadBearer(context.Request);
        if (token is null || token.Length > 3800)
        {
            return Results.BadRequest(new { code = "invalid_session_token" });
        }

        context.Response.Cookies.Append(SupportCredentials.CookieName, token, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = configuration["Support:PublicOrigin"]?.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                     ?? true,
            Path = "/api/v1/support"
        });
        return Results.NoContent();
    }

    private static async Task<IResult> AcceptTextAsync(HttpContext context, TextIntake request, ISupportIntake intake,
        CancellationToken cancellationToken)
    {
        var subject = request.Subject?.Trim();
        var body = request.Body?.Trim();
        if (subject is not { Length: > 0 and <= 200 } || body is not { Length: > 0 and <= 10000 } ||
            !TryReadRequestId(context, out var requestId))
        {
            return Results.BadRequest(new { code = "invalid_intake" });
        }

        var accepted = await intake.AcceptAsync(SupportAccessFilter.Current(context).Id, $"web:{requestId:N}",
            subject, body, null, cancellationToken);
        return Accepted(accepted);
    }

    private static async Task<IResult> AcceptVoiceAsync(HttpContext context, ISupportIntake intake,
        CancellationToken cancellationToken)
    {
        var header = context.Request.Headers["X-Support-Subject"];
        var subject = header.Count == 1 && header[0] is { Length: <= 2400 } encoded
            ? Uri.UnescapeDataString(encoded).Trim()
            : string.Empty;
        if (subject.Length is 0 or > 200 || !TryReadRequestId(context, out var requestId))
        {
            return Results.BadRequest(new { code = "invalid_intake" });
        }

        await using var audio = await SupportAudioUpload.ReadAsync(context.Request.Body, cancellationToken);
        if (audio is null)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        if (audio.Length == 0)
        {
            return Results.BadRequest(new { code = "empty_audio" });
        }

        var accepted = await intake.AcceptAsync(SupportAccessFilter.Current(context).Id, $"web:{requestId:N}",
            subject, null, audio, cancellationToken);
        return Accepted(accepted);
    }

    private static async Task<IResult> ReadIntakeAsync(HttpContext context, Guid id, ISupportIntake intakes,
        CancellationToken cancellationToken)
    {
        var actor = SupportAccessFilter.Current(context);
        var intake = await intakes.ReadAsync(id, actor.Id, cancellationToken);
        return intake is null ? Results.NotFound() : Results.Ok(intake);
    }

    private static async Task<IResult> ChangeStatusAsync(HttpContext context, Guid id, ChangeStatus request,
        ChangeSupportTicket handler, CancellationToken cancellationToken)
    {
        if (request.ExpectedVersion < 1)
        {
            return Results.BadRequest(new { code = "invalid_version" });
        }

        var result = await handler.StatusAsync(id, SupportAccessFilter.Current(context), request.Status,
            request.ExpectedVersion, cancellationToken);
        return result.IsSuccess
            ? Results.Ok(result.Value)
            : Results.Json(new { code = result.Error.Code }, statusCode: TicketResponses.ErrorStatus(result.Error));
    }

    private static async Task<IResult> IssueTelegramGrantAsync(HttpContext context, ISupportTelegramGrants grants,
        CancellationToken cancellationToken)
    {
        var code = await grants.IssueAsync(SupportAccessFilter.Current(context).Id, cancellationToken);
        return code is null ? Results.StatusCode(StatusCodes.Status403Forbidden) : Results.Ok(new { code });
    }

    private static bool TryReadRequestId(HttpContext context, out Guid id)
    {
        return Guid.TryParse(context.Request.Headers["Idempotency-Key"].ToString(), out id) && id != Guid.Empty;
    }

    private static IResult Accepted(SupportIntakeView? intake)
    {
        return intake is null
            ? Results.StatusCode(StatusCodes.Status403Forbidden)
            : Results.Accepted($"/api/v1/support/intakes/{intake.Id}", intake);
    }

    private sealed record TextIntake(string? Subject, string? Body);

    private sealed record ChangeStatus(TicketStatus Status, int ExpectedVersion);
}
