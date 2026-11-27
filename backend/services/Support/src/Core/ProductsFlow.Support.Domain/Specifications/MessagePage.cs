using ProductsFlow.Kernel.Domain.Pagination;
using ProductsFlow.Support.Domain.Entities;

namespace ProductsFlow.Support.Domain.Specifications;

/// <summary>
/// Страница сообщений с курсорами навигации.
/// </summary>
/// <param name="Items">Элементы страницы; пустая коллекция означает отсутствие совпадений.</param>
/// <param name="PageInfo">Навигация и сведения о странице.</param>
public sealed record MessagePage(IReadOnlyList<TicketMessage> Items, PageInfo PageInfo);
