using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;

namespace ProductsFlow.Identity.Domain.Repositories;

/// <summary>
/// Хранение учётных записей через границу инфраструктуры сервиса.
/// </summary>
public interface IUserRepository
{
    /// <summary>
    /// Проверяет наличие пользователя с указанным адресом электронной почты.
    /// </summary>
    /// <param name="email">Проверенный адрес электронной почты.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns><c>true</c> при выполнении условия; иначе <c>false</c>.</returns>
    Task<bool> ExistsByEmailAsync(Email email, CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает пользователя по адресу электронной почты.
    /// </summary>
    /// <param name="email">Проверенный адрес электронной почты.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    Task<User?> GetByEmailAsync(Email email, CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает запись по идентификатору.
    /// </summary>
    /// <param name="id">Идентификатор записи.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Получает пользователя и удерживает блокировку строки до завершения транзакции.
    /// </summary>
    /// <param name="id">Идентификатор записи.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Найденная запись либо <c>null</c>.</returns>
    Task<User?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Добавляет нового пользователя в текущую транзакцию.
    /// </summary>
    /// <param name="user">Учётная запись с изменениями и накопленными событиями.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task AddAsync(User user, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет подготовленные изменения в текущей транзакции без её фиксации.
    /// </summary>
    /// <param name="user">Учётная запись с изменениями и накопленными событиями.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task SaveAsync(User user, CancellationToken cancellationToken = default);
}
