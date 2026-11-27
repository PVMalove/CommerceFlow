using ProductsFlow.Kernel.Domain.Pagination;
using ProductsFlow.Support.Domain.Aggregates;

namespace ProductsFlow.Support.Domain.Specifications;

/// <summary>
/// Страница обращений с курсорами навигации.
/// </summary>
/// <param name="Items">Элементы страницы; пустая коллекция означает отсутствие совпадений.</param>
/// <param name="PageInfo">Навигация и сведения о странице.</param>
public sealed record TicketPage(IReadOnlyList<Ticket> Items, PageInfo PageInfo);
