using ProductsFlow.Support.Domain.Snapshots;

namespace ProductsFlow.Support.Application.Tickets;

/// <summary>
/// Содержит карточку и запрошенную страницу переписки.
/// </summary>
/// <param name="Ticket">Карточка обращения.</param>
/// <param name="Messages">Сообщения от старых к новым.</param>
public sealed record TicketDetail(SupportTicketView Ticket, TicketHistoryPage<TicketMessageState> Messages);
