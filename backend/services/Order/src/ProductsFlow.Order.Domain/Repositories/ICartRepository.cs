using ProductsFlow.Order.Domain.Aggregates;

namespace ProductsFlow.Order.Domain.Repositories;

/// <summary>
/// Хранение корзин через границу инфраструктуры сервиса.
/// </summary>
public interface ICartRepository
{
    /// <summary>
    /// Создаёт отсутствующую корзину пользователя и возвращает её под блокировкой.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Существующая или новая корзина под блокировкой текущей транзакции.</returns>
    Task<Cart> GetOrCreateForUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Возвращает корзину пользователя без создания отсутствующей корзины.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    Task<Cart?> GetForUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Блокирует корзину, содержащую указанную строку.
    /// </summary>
    /// <param name="lineId">Идентификатор строки корзины.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует; блокировка вне транзакции недопустима.</exception>
    Task<Cart?> GetLineOwnerAsync(Guid lineId, CancellationToken ct = default);

    /// <summary>
    /// Сохраняет подготовленные изменения в текущей транзакции без её фиксации.
    /// </summary>
    /// <param name="cart">Корзина с изменениями, подготовленными агрегатом.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task SaveAsync(Cart cart, CancellationToken ct = default);

    /// <summary>
    /// Возвращает корзину пользователя с блокировкой до завершения транзакции.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует; блокировка вне транзакции недопустима.</exception>
    Task<Cart?> GetLockedForUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Блокирует корзину со строками, закреплёнными за указанным заказом.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует; блокировка вне транзакции недопустима.</exception>
    Task<Cart?> GetLockedByOrderAsync(Guid orderId, CancellationToken ct = default);
}
