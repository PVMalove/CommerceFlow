using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Inventory.Application.Abstractions;
using ProductsFlow.Inventory.Application.Queries;
using ProductsFlow.Inventory.Host.Api.Authentication;
using ProductsFlow.Inventory.Host.Api.Http;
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
                AuthenticatedInventoryActor _,
                IQueryHandler<GetReservationByOrderQuery, InventoryReservationReadView> handler,
                InventoryHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(new GetReservationByOrderQuery(orderId), cancellationToken);
                return results.From(result);
            })
            .RequireAuthorization()
            .WithTags("Reservations")
            .WithName("GetInventoryReservationByOrder");
    }
}
