using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Products.Queries;

/// <summary>
/// Запрос авторитетной цены для оформления заказа.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Quantity">Запрошенное количество; положительное целое число.</param>
/// <param name="Actor">Вызывающий, прошедший обязательную аутентификацию HTTP-адаптера.</param>
public sealed record GetCheckoutQuoteQuery(Guid ProductId, int Quantity, CatalogActor Actor)
    : IQuery<CheckoutQuoteView>;
