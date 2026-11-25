using ProductsFlow.Order.Domain.Entities;

namespace ProductsFlow.Order.Domain.Repositories;

/// <summary>
/// Порт постановки исходящих команд саги в таблицу outbox текущей транзакции PostgreSQL.
/// </summary>
public interface ISagaCommandOutboxRepository
{
    /// <summary>
    /// Записывает команду резервирования строк заказа в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="lines">Снимок товарных строк заказа.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача постановки команды в outbox.</returns>
    Task EnqueueAsync(Guid orderId, IReadOnlyList<OrderLine> lines, CancellationToken cancellationToken = default);

    /// <summary>
    /// Записывает команду авторизации суммы в копейках с токеном PSP в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="amountKopecks">Сумма авторизации в копейках.</param>
    /// <param name="paymentMethodToken">Токен платёжного провайдера; не подлежит логированию.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача постановки команды в outbox.</returns>
    Task EnqueueAuthorizationAsync(
        Guid orderId,
        long amountKopecks,
        string paymentMethodToken,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Записывает команду освобождения резерва товаров заказа в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача постановки команды в outbox.</returns>
    Task EnqueueReleaseAsync(Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Записывает команду выделения зарезервированных товаров в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача постановки команды в outbox.</returns>
    Task EnqueueAllocationAsync(Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Записывает команду списания указанной авторизации в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="authorizationId">Идентификатор авторизации PSP.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача постановки команды в outbox.</returns>
    Task EnqueueCaptureAsync(Guid orderId, Guid authorizationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Записывает команду отмены указанной авторизации в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="authorizationId">Идентификатор авторизации PSP.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача постановки команды в outbox.</returns>
    Task EnqueueVoidAsync(Guid orderId, Guid authorizationId, CancellationToken cancellationToken = default);
}
