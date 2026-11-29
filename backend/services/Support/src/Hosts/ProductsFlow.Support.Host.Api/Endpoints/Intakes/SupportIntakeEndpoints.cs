using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Observability.Hardening;
using ProductsFlow.Support.Api.Authentication;
using ProductsFlow.Support.Application.Intakes;
using ProductsFlow.Support.Application.Intakes.Commands;
using ProductsFlow.Support.Host.Api.Authentication;

namespace ProductsFlow.Support.Host.Api.Endpoints.Intakes;

/// <summary>
/// REPR-эндпоинт идемпотентного приёма текстового обращения (<c>POST /api/v1/support/intakes/text</c>).
/// </summary>
public sealed class AcceptTextIntakeEndpoint : IEndpoint
{
    /// <summary>
    /// Тело запроса приёма текстового обращения.
    /// </summary>
    /// <param name="Subject">Тема обращения.</param>
    /// <param name="Body">Текст первого сообщения.</param>
    public sealed record Request(string? Subject, string? Body);

    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/v1/support")
            .AddEndpointFilter<SupportAccessFilter>()
            .MapPost("/intakes/text", async (
                HttpContext context,
                Request request,
                ICommandHandler<AcceptSupportIntakeCommand, SupportIntakeView> handler,
                CancellationToken cancellationToken) =>
            {
                if (!SupportIntakeEndpointHelpers.TryReadIdempotencyKey(context.Request, out var requestId))
                {
                    return Results.BadRequest(new { code = "invalid_intake" });
                }

                var actor = AuthenticatedSupportActor.From(context);
                var result = await handler.Handle(
                    new AcceptSupportIntakeCommand(
                        actor.Value.Id,
                        $"web:{requestId:N}",
                        request.Subject ?? string.Empty,
                        request.Body,
                        Audio: null),
                    cancellationToken);

                return SupportIntakeEndpointHelpers.ToAcceptedResult(result);
            });
    }
}

/// <summary>
/// REPR-эндпоинт идемпотентного приёма голосового обращения (<c>POST /api/v1/support/intakes/voice</c>).
/// </summary>
public sealed class AcceptVoiceIntakeEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/v1/support")
            .AddEndpointFilter<SupportAccessFilter>()
            .MapPost("/intakes/voice", async (
                HttpContext context,
                ICommandHandler<AcceptSupportIntakeCommand, SupportIntakeView> handler,
                CancellationToken cancellationToken) =>
            {
                var header = context.Request.Headers["X-Support-Subject"];
                var subject = header.Count == 1 && header[0] is { Length: <= 2400 } encoded
                    ? Uri.UnescapeDataString(encoded).Trim()
                    : string.Empty;

                if (subject.Length is 0 or > 200 || !SupportIntakeEndpointHelpers.TryReadIdempotencyKey(context.Request, out var requestId))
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

                var actor = AuthenticatedSupportActor.From(context);
                var result = await handler.Handle(
                    new AcceptSupportIntakeCommand(
                        actor.Value.Id,
                        $"web:{requestId:N}",
                        subject,
                        Text: null,
                        Audio: audio),
                    cancellationToken);

                return SupportIntakeEndpointHelpers.ToAcceptedResult(result);
            })
            .RequireRateLimiting(ProductsFlowRateLimitPolicies.Upload);
    }
}

/// <summary>
/// REPR-эндпоинт чтения статуса заявки приёма обращения (<c>GET /api/v1/support/intakes/{id:guid}</c>).
/// </summary>
public sealed class GetIntakeEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/v1/support")
            .AddEndpointFilter<SupportAccessFilter>()
            .MapGet("/intakes/{id:guid}", async (
                HttpContext context,
                Guid id,
                IQueryHandler<GetSupportIntakeQuery, SupportIntakeView> handler,
                CancellationToken cancellationToken) =>
            {
                var actor = AuthenticatedSupportActor.From(context);
                var result = await handler.Handle(new GetSupportIntakeQuery(id, actor.Value.Id), cancellationToken);
                return result.IsSuccess ? Results.Ok(result.Value) : Results.NotFound();
            });
    }
}

internal static class SupportIntakeEndpointHelpers
{
    internal static bool TryReadIdempotencyKey(HttpRequest request, out Guid id) =>
        Guid.TryParse(request.Headers["Idempotency-Key"].ToString(), out id) && id != Guid.Empty;

    internal static IResult ToAcceptedResult(CSharpFunctionalExtensions.Result<SupportIntakeView, DomainError> result)
    {
        if (result.IsSuccess)
        {
            return Results.Accepted($"/api/v1/support/intakes/{result.Value.Id}", result.Value);
        }

        return result.Error.Type == ErrorType.Validation
            ? Results.BadRequest(new { code = "invalid_intake" })
            : Results.StatusCode(StatusCodes.Status403Forbidden);
    }
}
