using ProductsFlow.Payment.Domain.Aggregates;

namespace ProductsFlow.Payment.Domain.Repositories;

/// <summary>
/// Хранение авторизаций PSP через границу инфраструктуры сервиса.
/// </summary>
public interface IPaymentAuthorizationRepository
{
    /// <summary>
    /// Возвращает авторизацию по ключу авторизации, отмены или списания.
    /// </summary>
    /// <param name="key">Ключ идемпотентности операции.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    Task<PaymentAuthorization?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default);

    /// <summary>
    /// Возвращает авторизацию с блокировкой для изменения в текущей транзакции.
    /// </summary>
    /// <param name="id">Идентификатор записи.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    Task<PaymentAuthorization?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Пытается добавить авторизацию, не создавая повтор для того же ключа идемпотентности.
    /// </summary>
    /// <param name="payment">Авторизация с изменениями, подготовленными агрегатом.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns><c>true</c>, если авторизация добавлена; <c>false</c>, если такой ключ уже существует.</returns>
    Task<bool> AddAsync(PaymentAuthorization payment, CancellationToken ct = default);

    /// <summary>
    /// Сохраняет подготовленные изменения в текущей транзакции без её фиксации.
    /// </summary>
    /// <param name="payment">Авторизация с изменениями, подготовленными агрегатом.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task SaveAsync(PaymentAuthorization payment, CancellationToken ct = default);
}
