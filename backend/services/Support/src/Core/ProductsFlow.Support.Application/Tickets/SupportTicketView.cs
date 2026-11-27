using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Application.Tickets;

/// <summary>
/// Содержит данные карточки обращения и версию для конкурентных изменений.
/// </summary>
/// <param name="Id">Идентификатор обращения.</param>
/// <param name="Subject">Тема обращения.</param>
/// <param name="Status">Этап обработки.</param>
/// <param name="Version">Версия состояния для записи.</param>
/// <param name="CreatedAt">Время исходного обращения.</param>
/// <param name="Body">Текст первого сообщения с учётом модерации.</param>
/// <param name="AuthorId">Идентификатор автора либо <c>null</c> для обезличенного обращения.</param>
public sealed record SupportTicketView(
    Guid Id,
    string Subject,
    TicketStatus Status,
    int Version,
    DateTimeOffset CreatedAt,
    string Body,
    Guid? AuthorId)
{
    /// <summary>
    /// Создаёт карточку из актуального состояния обращения.
    /// </summary>
    /// <param name="ticket">Агрегат обращения.</param>
    /// <param name="version">Сохранённая версия.</param>
    /// <returns>Карточка обращения.</returns>
    public static SupportTicketView From(Ticket ticket, int version)
    {
        return new SupportTicketView(ticket.Id, ticket.Subject, ticket.Status, version, ticket.CreatedAt,
            ticket.Messages[0].Body, ticket.AuthorId);
    }
}
