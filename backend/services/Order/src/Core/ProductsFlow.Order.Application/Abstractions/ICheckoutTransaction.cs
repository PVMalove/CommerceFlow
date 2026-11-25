using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Order.Contracts.Sagas;
using ProductsFlow.Order.Domain.Repositories;

namespace ProductsFlow.Order.Application.Abstractions;

/// <summary>
/// Объединяет корзину, заказ, ключ идемпотентности и запуск саги в одну локальную транзакцию.
/// </summary>
public interface ICheckoutTransaction : IUnitOfWork
{
    /// <summary>
    /// Корзины, блокируемые на время оформления.
    /// </summary>
    ICartRepository Carts
    {
        get;
    }

    /// <summary>
    /// Заказы, сохраняемые в текущей транзакции.
    /// </summary>
    IOrderRepository Orders
    {
        get;
    }

    /// <summary>
    /// Ключи повторных запросов в пределах покупателя.
    /// </summary>
    IIdempotencyKeyRepository IdempotencyKeys
    {
        get;
    }

    /// <summary>
    /// Добавляет запуск саги в transactional outbox без публикации до фиксации checkout.
    /// </summary>
    /// <param name="message">Снимок запуска с идентификатором созданного заказа.</param>
    /// <param name="cancellationToken">Токен отмены записи.</param>
    /// <returns>Задача подготовки сообщения к сохранению; доставка выполняется после фиксации.</returns>
    Task EnqueueSagaAsync(StartOrderSaga message, CancellationToken cancellationToken = default);
}
