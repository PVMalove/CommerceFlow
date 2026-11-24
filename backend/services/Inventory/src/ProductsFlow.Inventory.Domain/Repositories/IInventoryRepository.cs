using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.Repositories;

/// <summary>
/// Хранение остатков через границу инфраструктуры сервиса.
/// </summary>
public interface IInventoryRepository
{
    /// <summary>
    /// Возвращает снимок остатка товара без блокировки для изменения.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    Task<Aggregates.Inventory?> GetByProductIdAsync(Guid productId, CancellationToken ct = default);

    /// <summary>
    /// Пытается создать нулевой остаток без перезаписи существующей записи.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns><c>true</c>, если нулевой остаток создан; <c>false</c>, если запись уже существовала.</returns>
    Task<bool> CreateZeroAsync(Guid productId, CancellationToken ct = default);

    /// <summary>
    /// Изменяет остаток под блокировкой и записывает аудит и событие в текущей транзакции.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="delta">Изменение количества единиц; отрицательное значение уменьшает остаток.</param>
    /// <param name="reason">Причина освобождения резерва или возврата товаров.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Успешное значение либо доменная ошибка. <c>null</c> означает отсутствие исходной записи.</returns>
    Task<Result<Aggregates.Inventory, DomainError>?> AdjustAsync(Guid productId, int delta, string reason,
        CancellationToken ct = default);

    /// <summary>
    /// Блокирует остаток и резервирует доступное количество в текущей транзакции.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="quantity">Количество единиц товара; положительное значение проверяется доменной операцией.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Успешное значение либо доменная ошибка. <c>null</c> означает отсутствие исходной записи.</returns>
    Task<Result<Aggregates.Inventory, DomainError>?> ReserveAsync(Guid productId, int quantity,
        CancellationToken ct = default);

    /// <summary>
    /// Освобождает указанное количество из резерва товара в текущей транзакции.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="quantity">Количество единиц товара; положительное значение проверяется доменной операцией.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Успешное значение либо доменная ошибка. <c>null</c> означает отсутствие исходной записи.</returns>
    Task<Result<Aggregates.Inventory, DomainError>?> ReleaseAsync(Guid productId, int quantity,
        CancellationToken ct = default);
}
