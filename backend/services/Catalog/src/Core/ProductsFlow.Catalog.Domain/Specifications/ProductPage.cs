using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Kernel.Domain.Pagination;

namespace ProductsFlow.Catalog.Domain.Specifications;

/// <summary>
/// Страница неизменяемых снимков витрины с курсорами; элементы не являются агрегатами для записи.
/// </summary>
/// <param name="Items">Элементы страницы; пустая коллекция означает отсутствие совпадений.</param>
/// <param name="PageInfo">Навигация и сведения о странице.</param>
public sealed record ProductPage(IReadOnlyList<ProductState> Items, PageInfo PageInfo);
