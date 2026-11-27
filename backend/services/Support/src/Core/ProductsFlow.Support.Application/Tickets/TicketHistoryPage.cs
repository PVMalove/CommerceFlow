using ProductsFlow.Support.Domain.Specifications;

namespace ProductsFlow.Support.Application.Tickets;

/// <summary>
/// Содержит элементы страницы и границы соседних страниц.
/// </summary>
/// <typeparam name="T">Тип карточки или сообщения.</typeparam>
/// <param name="Items">Элементы в порядке отображения.</param>
/// <param name="Next">Позиция следующей страницы либо <c>null</c>.</param>
/// <param name="Previous">Позиция предыдущей страницы либо <c>null</c>.</param>
public sealed record TicketHistoryPage<T>(IReadOnlyList<T> Items, Cursor? Next, Cursor? Previous);
