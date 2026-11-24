using ProductsFlow.Order.Domain.Entities;

namespace ProductsFlow.Order.Domain.Repositories;

/// <summary>
/// Хранение исходящих команд саги через границу инфраструктуры сервиса.
/// </summary>
public interface ISagaCommandOutboxRepository
{
    /// <summary>
    /// Записывает команду резервирования строк заказа в текущую транзакцию outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="lines">Снимок товарных строк для операции.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task EnqueueAsync(Guid orderId, IReadOnlyList<OrderLine> lines, CancellationToken ct = default);

    /// <summary>
    /// Записывает команду авторизации суммы в копейках с токеном PSP в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="amountKopecks">Сумма авторизации в копейках.</param>
    /// <param name="paymentMethodToken">Токен платёжного провайдера; значение не предназначено для журналирования.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task EnqueueAuthorizationAsync(Guid orderId, long amountKopecks, string paymentMethodToken,
        CancellationToken ct = default);

    /// <summary>
    /// Записывает команду освобождения товаров заказа в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task EnqueueReleaseAsync(Guid orderId, CancellationToken ct = default);

    /// <summary>
    /// Записывает команду выделения зарезервированных товаров в текущую транзакцию outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task EnqueueAllocationAsync(Guid orderId, CancellationToken ct = default);

    /// <summary>
    /// Записывает команду списания указанной авторизации в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="authorizationId">Идентификатор авторизации PSP.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task EnqueueCaptureAsync(Guid orderId, Guid authorizationId, CancellationToken ct = default);

    /// <summary>
    /// Записывает команду отмены указанной авторизации в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="authorizationId">Идентификатор авторизации PSP.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task EnqueueVoidAsync(Guid orderId, Guid authorizationId, CancellationToken ct = default);
}
