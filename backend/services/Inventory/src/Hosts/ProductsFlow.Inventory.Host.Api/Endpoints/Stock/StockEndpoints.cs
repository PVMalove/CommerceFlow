using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductsFlow.Inventory.Application.Abstractions;
using ProductsFlow.Inventory.Application.Queries;
using ProductsFlow.Inventory.Application.Stock;
using ProductsFlow.Inventory.Application.Stock.AdjustStock;
using ProductsFlow.Inventory.Application.Stock.CreateZero;
using ProductsFlow.Inventory.Host.Api.Authentication;
using ProductsFlow.Inventory.Host.Api.Http;
using ProductsFlow.Inventory.ReadModel.MongoDb;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Observability.Hardening;

namespace ProductsFlow.Inventory.Host.Api.Endpoints.Stock;

/// <summary>
/// Чтение документной проекции остатка товара из MongoDB Read-Model БД: <c>GET /api/v1/inventory/{productId}</c>.
/// </summary>
public sealed class GetStockEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/inventory/{productId}", static async (
                [FromRoute] Guid productId,
                HttpContext httpContext,
                IQueryHandler<GetInventoryStockQuery, InventoryStockReadView> handler,
                InventoryHttpResults results,
                IOptionsMonitor<InventoryMongoOptions> mongoOptions,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(new GetInventoryStockQuery(productId), cancellationToken);
                if (result.IsSuccess)
                {
                    var stock = result.Value;
                    var ageMs = Math.Max(0, (long)(clock.GetUtcNow() - stock.UpdatedAtUtc).TotalMilliseconds);
                    httpContext.Response.Headers["X-Inventory-Projection-Version"] =
                        stock.ProjectionVersion.ToString(CultureInfo.InvariantCulture);
                    httpContext.Response.Headers["X-Inventory-Projection-Age-Ms"] =
                        ageMs.ToString(CultureInfo.InvariantCulture);

                    var options = mongoOptions.CurrentValue;
                    if (options.EnforceStrictFreshnessOnApi && ageMs > options.FreshnessBudgetSeconds * 1000L)
                    {
                        httpContext.Response.Headers["Retry-After"] = "2";
                        return Results.Json(
                            new
                            {
                                error = new
                                {
                                    code = "inventory_projection_stale",
                                    message = "Проекция остатка устарела сверх бюджета свежести; повторите запрос позже."
                                }
                            },
                            statusCode: StatusCodes.Status503ServiceUnavailable);
                    }

                    var etag = HttpCacheHeaders.ComputeWeakETag(
                        $"{stock.ProductId:N}:{stock.Quantity}:{stock.Reserved}:{stock.Available}:{stock.ProjectionVersion}:{stock.UpdatedAtUtc.UtcTicks}");
                    var notModified = HttpCacheHeaders.TryApplyPublicCache(
                        httpContext,
                        etag,
                        maxAgeSeconds: 5,
                        staleWhileRevalidateSeconds: 15);
                    if (notModified is not null)
                    {
                        return notModified;
                    }
                }

                return results.From(result);
            })
            .WithTags("Inventory")
            .WithName("GetInventoryStock");
    }
}

/// <summary>
/// Идемпотентная инициализация нулевого остатка товара в PostgreSQL Write DB: <c>POST /api/v1/inventory/{productId}/initialize</c>.
/// </summary>
public sealed class CreateZeroStockEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/inventory/{productId}/initialize", static async (
                [FromRoute] Guid productId,
                AuthenticatedInventoryActor _,
                ICommandHandler<CreateZeroInventoryCommand, InventoryView> handler,
                InventoryHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(new CreateZeroInventoryCommand(productId), cancellationToken);
                return results.From(result, StatusCodes.Status201Created);
            })
            .RequireAuthorization()
            .WithTags("Inventory")
            .WithName("CreateZeroInventoryStock");
    }
}

/// <summary>
/// Входной HTTP DTO корректировки складского остатка (<c>snake_case</c> JSON).
/// </summary>
/// <param name="Delta">Изменение количества единиц товара.</param>
/// <param name="Reason">Непустая причина корректировки для журнала аудита.</param>
public sealed record AdjustStockRequest(int Delta, string? Reason);

/// <summary>
/// Аудитируемая корректировка остатка администратором: <c>POST /api/v1/inventory/{productId}/adjust</c>.
/// </summary>
public sealed class AdjustStockEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/inventory/{productId}/adjust", static async (
                [FromRoute] Guid productId,
                [FromBody] AdjustStockRequest request,
                AuthenticatedInventoryActor actor,
                ICommandHandler<AdjustInventoryStockCommand, InventoryView> handler,
                InventoryHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var command = new AdjustInventoryStockCommand(
                    actor.Actor,
                    productId,
                    request.Delta,
                    request.Reason ?? string.Empty);

                var result = await handler.Handle(command, cancellationToken);
                return results.From(result);
            })
            .RequireAuthorization()
            .WithTags("Inventory")
            .WithName("AdjustInventoryStock");
    }
}
