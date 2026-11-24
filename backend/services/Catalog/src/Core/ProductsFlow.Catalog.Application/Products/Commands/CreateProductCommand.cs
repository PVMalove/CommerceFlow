using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Products.Commands;

/// <summary>
/// Команда создания карточки товара.
/// </summary>
/// <param name="Actor">Подтверждённый владелец создаваемого товара.</param>
/// <param name="Name">Название длиной от 3 до 100 символов.</param>
/// <param name="Description">Описание товара.</param>
/// <param name="Price">Неотрицательная точная цена в рублях.</param>
/// <param name="Category">Категория длиной от 3 до 100 символов.</param>
public sealed record CreateProductCommand(
    CatalogActor Actor,
    string Name,
    string Description,
    decimal Price,
    string Category) : ICommand<ProductView>;
