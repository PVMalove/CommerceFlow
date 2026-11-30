using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ProductsFlow.Inventory.Application.Abstractions;
using ProductsFlow.Inventory.Application.Queries;
using ProductsFlow.Inventory.Host.Api.Authentication;
using ProductsFlow.Inventory.Host.Api.Http;
using ProductsFlow.Inventory.ReadModel.MongoDb;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Inventory.Host.Api.Endpoints.Reservations;

/// <summary>
/// Чтение документной карточки резерва заказа из MongoDB Read-Model БД: <c>GET /api/v1/inventory/reservations/{orderId}</c>.
/// </summary>
public sealed class GetReservationEndpoint : IEndpoint
{
    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/inventory/reservations/{orderId}", static async (
                [FromRoute] Guid orderId,
                HttpContext httpContext,
                AuthenticatedInventoryActor _,
                IQueryHandler<GetReservationByOrderQuery, InventoryReservationReadView> handler,
                InventoryHttpResults results,
                IOptionsMonitor<InventoryMongoOptions> mongoOptions,
                TimeProvider clock,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(new GetReservationByOrderQuery(orderId), cancellationToken);
                if (result.IsSuccess)
                {
                    var reservation = result.Value;
                    var ageMs = Math.Max(0, (long)(clock.GetUtcNow() - reservation.UpdatedAtUtc).TotalMilliseconds);
                    httpContext.Response.Headers["X-Inventory-Projection-Version"] =
                        reservation.ProjectionVersion.ToString(CultureInfo.InvariantCulture);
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
                                    message = "Проекция резерва устарела сверх бюджета свежести; повторите запрос позже."
                                }
                            },
                            statusCode: StatusCodes.Status503ServiceUnavailable);
                    }
                }

                return results.From(result);
            })
            .RequireAuthorization()
            .WithTags("Reservations")
            .WithName("GetInventoryReservationByOrder");
    }
}
