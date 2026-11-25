using ProductsFlow.Order.Domain.Aggregates;

namespace ProductsFlow.Order.Domain.Repositories;

/// <summary>
/// Порт хранения серверных корзин в транзакции PostgreSQL.
/// </summary>
public interface ICartRepository
{
    /// <summary>
    /// Создаёт отсутствующую корзину покупателя и возвращает её под блокировкой текущей транзакции.
    /// </summary>
    /// <param name="userId">Идентификатор покупателя.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Существующая или новая корзина под блокировкой.</returns>
    Task<Cart> GetOrCreateForUserAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает корзину покупателя без создания отсутствующей записи.
    /// </summary>
    /// <param name="userId">Идентификатор покупателя.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная корзина либо <c>null</c>.</returns>
    Task<Cart?> GetForUserAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Блокирует корзину, содержащую указанную строку.
    /// </summary>
    /// <param name="lineId">Идентификатор строки корзины.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная корзина либо <c>null</c>.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует.</exception>
    Task<Cart?> GetLineOwnerAsync(Guid lineId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет изменения корзины в текущей транзакции без её фиксации.
    /// </summary>
    /// <param name="cart">Агрегат корзины с подготовленными изменениями.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача сохранения корзины.</returns>
    Task SaveAsync(Cart cart, CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает корзину покупателя с пессимистичной блокировкой до завершения транзакции.
    /// </summary>
    /// <param name="userId">Идентификатор покупателя.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная корзина либо <c>null</c>.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует.</exception>
    Task<Cart?> GetLockedForUserAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Блокирует корзину со строками, закреплёнными за указанным заказом.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная корзина либо <c>null</c>.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует.</exception>
    Task<Cart?> GetLockedByOrderAsync(Guid orderId, CancellationToken cancellationToken = default);
}
