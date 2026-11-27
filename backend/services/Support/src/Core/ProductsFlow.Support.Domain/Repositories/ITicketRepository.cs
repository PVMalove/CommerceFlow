using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Domain.Specifications;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Domain.Repositories;

/// <summary>
/// Хранение обращений и сообщений через границу инфраструктуры сервиса.
/// </summary>
public interface ITicketRepository
{
    /// <summary>
    /// Создаёт запись после проверки доменных правил.
    /// </summary>
    /// <param name="ticket">Обращение с первым сообщением.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Сохранённое обращение с первым сообщением.</returns>
    Task<Ticket> CreateAsync(Ticket ticket, CancellationToken cancellationToken = default);

    /// <summary>
    /// Дедуплицирует событие удаления пользователя и обезличивает связанные обращения.
    /// </summary>
    /// <param name="messageId">Идентификатор сообщения для изменения или дедупликации.</param>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns><c>true</c> для впервые обработанного события; <c>false</c> для дубликата.</returns>
    Task<bool> ProcessUserDeletedAsync(long messageId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет сообщение обращения с учётом прав участника.
    /// </summary>
    /// <param name="ticketId">Идентификатор обращения.</param>
    /// <param name="actorId">Идентификатор участника, от имени которого изменяются данные.</param>
    /// <param name="body">Тело сообщения или текст, проверяемый операцией.</param>
    /// <param name="isAdmin">Признак полномочий администратора.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Обновлённое обращение; <c>null</c>, если доступное участнику обращение не найдено.</returns>
    Task<Ticket?> AddMessageAsync(Guid ticketId, Guid actorId, string body, bool isAdmin,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет переход статуса обращения с проверкой прав участника.
    /// </summary>
    /// <param name="ticketId">Идентификатор обращения.</param>
    /// <param name="actorId">Идентификатор участника, от имени которого изменяются данные.</param>
    /// <param name="status">Целевое состояние жизненного цикла.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Обновлённое обращение; <c>null</c>, если доступное участнику обращение не найдено.</returns>
    Task<Ticket?> ChangeStatusAsync(Guid ticketId, Guid actorId, TicketStatus status,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет изменение текста сообщения с проверкой авторства и доступности обращения.
    /// </summary>
    /// <param name="ticketId">Идентификатор обращения.</param>
    /// <param name="messageId">Идентификатор сообщения для изменения или дедупликации.</param>
    /// <param name="actorId">Идентификатор участника, от имени которого изменяются данные.</param>
    /// <param name="body">Тело сообщения или текст, проверяемый операцией.</param>
    /// <param name="isAdmin">Признак полномочий администратора.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Обновлённое обращение; <c>null</c>, если обращение или доступное сообщение не найдено.</returns>
    Task<Ticket?> EditMessageAsync(Guid ticketId, Guid messageId, Guid actorId, string body, bool isAdmin = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет удаление сообщения с учётом авторства и прав администратора.
    /// </summary>
    /// <param name="ticketId">Идентификатор обращения.</param>
    /// <param name="messageId">Идентификатор сообщения для изменения или дедупликации.</param>
    /// <param name="actorId">Идентификатор участника, от имени которого изменяются данные.</param>
    /// <param name="isAdmin">Признак полномочий администратора.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Обновлённое обращение; <c>null</c>, если обращение или доступное сообщение не найдено.</returns>
    Task<Ticket?> DeleteMessageAsync(Guid ticketId, Guid messageId, Guid actorId, bool isAdmin,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает обращение, только если оно принадлежит указанному автору.
    /// </summary>
    /// <param name="ticketId">Идентификатор обращения.</param>
    /// <param name="authorId">Идентификатор автора обращения или сообщения.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    Task<Ticket?> GetForAuthorAsync(Guid ticketId, Guid authorId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает запись по идентификатору.
    /// </summary>
    /// <param name="ticketId">Идентификатор обращения.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    Task<Ticket?> GetByIdAsync(Guid ticketId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает страницу обращений указанного автора.
    /// </summary>
    /// <param name="authorId">Идентификатор автора обращения или сообщения.</param>
    /// <param name="limit">Максимальное количество записей в странице или пакете.</param>
    /// <param name="after">Курсор следующей страницы; <c>null</c> не ограничивает начало выборки.</param>
    /// <param name="before">Курсор предыдущей страницы; <c>null</c> не ограничивает конец выборки.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Страница с навигацией; коллекция элементов пуста, если совпадений нет.</returns>
    Task<TicketPage> ListForAuthorAsync(Guid authorId, int limit, Cursor? after = null, Cursor? before = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает страницу всех обращений с курсорами навигации.
    /// </summary>
    /// <param name="limit">Максимальное количество записей в странице или пакете.</param>
    /// <param name="after">Курсор следующей страницы; <c>null</c> не ограничивает начало выборки.</param>
    /// <param name="before">Курсор предыдущей страницы; <c>null</c> не ограничивает конец выборки.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Страница с навигацией; коллекция элементов пуста, если совпадений нет.</returns>
    Task<TicketPage> ListAllAsync(int limit, Cursor? after = null, Cursor? before = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает страницу сообщений указанного обращения.
    /// </summary>
    /// <param name="ticketId">Идентификатор обращения.</param>
    /// <param name="limit">Максимальное количество записей в странице или пакете.</param>
    /// <param name="after">Курсор следующей страницы; <c>null</c> не ограничивает начало выборки.</param>
    /// <param name="before">Курсор предыдущей страницы; <c>null</c> не ограничивает конец выборки.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Страница с навигацией; коллекция элементов пуста, если совпадений нет.</returns>
    Task<MessagePage> ListMessagesAsync(Guid ticketId, int limit, Cursor? after = null, Cursor? before = null,
        CancellationToken cancellationToken = default);
}
