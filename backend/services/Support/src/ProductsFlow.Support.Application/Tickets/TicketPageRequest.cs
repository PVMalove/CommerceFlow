using ProductsFlow.Support.Domain.Specifications;

namespace ProductsFlow.Support.Application.Tickets;

/// <summary>
/// Ограничивает размер страницы и задаёт направление навигации.
/// </summary>
/// <param name="Limit">Число элементов от 1 до 100.</param>
/// <param name="After">Начало следующей страницы.</param>
/// <param name="Before">Конец предыдущей страницы.</param>
public sealed record TicketPageRequest(int Limit, Cursor? After = null, Cursor? Before = null);
