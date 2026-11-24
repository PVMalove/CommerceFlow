using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Products.Commands;

/// <summary>
/// Команда активации товара.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Actor">Подтверждённый вызывающий.</param>
public sealed record ActivateProductCommand(Guid ProductId, CatalogActor Actor) : ICommand<ProductView>;
