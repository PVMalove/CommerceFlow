using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Products.Commands;

/// <summary>
/// Команда частичного изменения карточки товара.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Actor">Подтверждённый вызывающий.</param>
/// <param name="Name">Новое название либо <c>null</c> для сохранения прежнего.</param>
/// <param name="Description">Новое описание либо <c>null</c>.</param>
/// <param name="Price">Новая точная цена в рублях либо <c>null</c>.</param>
/// <param name="Category">Новая категория либо <c>null</c>.</param>
public sealed record UpdateProductCommand(
    Guid ProductId,
    CatalogActor Actor,
    string? Name = null,
    string? Description = null,
    decimal? Price = null,
    string? Category = null) : ICommand<ProductView>;
