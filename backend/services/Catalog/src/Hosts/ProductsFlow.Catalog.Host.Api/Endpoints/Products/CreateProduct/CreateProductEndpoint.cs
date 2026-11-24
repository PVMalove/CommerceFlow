using Microsoft.AspNetCore.Mvc;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Api.Filters;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Commands;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.CreateProduct;

/// <summary>
/// Создание нового товара (<c>POST /api/v1/products</c>).
/// </summary>
internal sealed class CreateProductEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/products", static async (
                CreateProductRequest request,
                AuthenticatedActor actor,
                [FromServices] ICommandHandler<CreateProductCommand, ProductView> handler,
                [FromServices] CatalogHttpResults results,
                CancellationToken cancellationToken) =>
            {
                var result = await handler.Handle(request.ToCommand(actor), cancellationToken);
                return result.MatchCreated(results);
            })
            .RequireAuthorization()
            .WithRequestValidation<CreateProductRequest>()
            .WithName("CreateProduct")
            .WithSummary("Создаёт новый товар в каталоге от имени аутентифицированного пользователя")
            .WithTags(EndpointTags.Products)
            .Produces<ApiResponse<ProductView>>(StatusCodes.Status201Created)
            .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity);
    }
}
