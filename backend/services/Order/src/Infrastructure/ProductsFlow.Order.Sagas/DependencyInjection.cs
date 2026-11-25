using MassTransit;
using Microsoft.Extensions.DependencyInjection;

namespace ProductsFlow.Order.Sagas;

/// <summary>
/// Совместимый фасад регистрации саги заказа, делегирующий вызовы в <see cref="Inject"/>.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Добавляет контекст и службы; транспорт регистрируется отдельно через AddOrderSagaStateMachine.
    /// </summary>
    /// <param name="services">Коллекция регистрируемых зависимостей.</param>
    /// <param name="connectionString">Строка подключения PostgreSQL; не должна попадать в журналы.</param>
    /// <param name="options">Параметры контекста или выполнения процесса; <c>null</c> означает отсутствие значения.</param>
    /// <returns>Та же коллекция зависимостей для продолжения регистрации.</returns>
    public static IServiceCollection AddOrderSagaPersistence(IServiceCollection services, string connectionString,
        OrderSagaOptions? options = null) =>
        Inject.AddOrderSagaPersistence(services, connectionString, options);

    /// <summary>
    /// Добавляет EF Core saga repository с блокировками PostgreSQL и надёжный consumer/bus outbox.
    /// </summary>
    /// <param name="registration">Регистрация потребителей и транспорта MassTransit.</param>
    public static void AddOrderSagaStateMachine(IBusRegistrationConfigurator registration) =>
        Inject.AddOrderSagaStateMachine(registration);

    /// <summary>
    /// Запускает сагу через RabbitMQ и фоновую доставку сохранённых таймаутов; схема должна быть подготовлена заранее.
    /// </summary>
    /// <param name="services">Коллекция регистрируемых зависимостей.</param>
    /// <param name="connectionString">Строка подключения PostgreSQL; не должна попадать в журналы.</param>
    /// <param name="rabbitMqAddress">Адрес RabbitMQ.</param>
    /// <param name="username">Имя пользователя RabbitMQ.</param>
    /// <param name="password">Пароль подключения или проверенный пароль согласно контракту; значение не журналируется.</param>
    /// <param name="options">Параметры контекста или выполнения процесса; <c>null</c> означает отсутствие значения.</param>
    /// <returns>Та же коллекция зависимостей для продолжения регистрации.</returns>
    public static IServiceCollection AddOrderSaga(IServiceCollection services, string connectionString,
        Uri rabbitMqAddress,
        string username, string password, OrderSagaOptions? options = null) =>
        Inject.AddOrderSaga(services, connectionString, rabbitMqAddress, username, password, options);
}
