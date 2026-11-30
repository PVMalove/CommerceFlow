using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Products.Queries;

/// <summary>
/// Позиция пакетного запроса авторитетных цен для оформления заказа.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Quantity">Запрошенное количество; положительное целое число.</param>
public sealed record CheckoutQuoteBatchItem(Guid ProductId, int Quantity);

/// <summary>
/// Пакетный запрос авторитетных цен для списка товаров в одной транзакции чтения БД без N+1.
/// </summary>
/// <param name="Items">Уникальные позиции корзины с положительным количеством (от 1 до 100).</param>
/// <param name="Actor">Вызывающий, прошедший обязательную аутентификацию адаптера.</param>
public sealed record GetCheckoutQuotesBatchQuery(
    IReadOnlyList<CheckoutQuoteBatchItem> Items,
    CatalogActor Actor) : IQuery<IReadOnlyList<CheckoutQuoteView>>;
