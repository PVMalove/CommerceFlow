using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using ProductsFlow.Order.Sagas.Persistence;
using ProductsFlow.Order.Sagas.Timeouts;

namespace ProductsFlow.Order.Sagas;

/// <summary>
/// Регистрирует состояние, transactional outbox, обработку таймеров и транспорт саги заказа.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Добавляет контекст и службы; транспорт регистрируется отдельно через AddOrderSagaStateMachine.
    /// </summary>
    /// <param name="services">Коллекция регистрируемых зависимостей.</param>
    /// <param name="connectionString">Строка подключения PostgreSQL; не должна попадать в журналы.</param>
    /// <param name="options">Параметры контекста или выполнения процесса; <c>null</c> означает значения по умолчанию.</param>
    /// <returns>Та же коллекция зависимостей для продолжения регистрации.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Таймаут, интервал проверки или размер пакета неположительны.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> или <paramref name="connectionString"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Требуемая строка подключения пуста или состоит из пробелов.</exception>
    public static IServiceCollection AddOrderSagaPersistence(this IServiceCollection services, string connectionString,
        OrderSagaOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        options ??= new OrderSagaOptions();
        if (options.OperationTimeout <= TimeSpan.Zero || options.TimeoutPollInterval <= TimeSpan.Zero ||
            options.TimeoutBatchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Saga timeouts and batch size must be positive.");
        }

        services.AddSingleton(options);
        services.Configure<MassTransitHostOptions>(host =>
        {
            host.WaitUntilStarted = true;
            host.StartTimeout = TimeSpan.FromSeconds(30);
            host.StopTimeout = TimeSpan.FromSeconds(30);
        });
        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContext<OrderSagaDbContext>(builder => builder.UseNpgsql(connectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "order_saga")));
        services.AddScoped<OrderSagaTimeoutDispatcher>();
        return services;
    }

    /// <summary>
    /// Добавляет EF Core saga repository с блокировками PostgreSQL и надёжный consumer/bus outbox.
    /// </summary>
    /// <param name="registration">Регистрация потребителей и транспорта MassTransit.</param>
    /// <exception cref="ArgumentNullException"><paramref name="registration"/> равен <c>null</c>.</exception>
    public static void AddOrderSagaStateMachine(this IBusRegistrationConfigurator registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        registration.AddSagaStateMachine<OrderSagaStateMachine, OrderSagaState>()
            .EntityFrameworkRepository(repository =>
            {
                repository.ConcurrencyMode = ConcurrencyMode.Pessimistic;
                repository.ExistingDbContext<OrderSagaDbContext>();
                repository.UsePostgres();
            });
        registration.AddEntityFrameworkOutbox<OrderSagaDbContext>(outbox =>
        {
            outbox.UsePostgres();
            outbox.UseBusOutbox();
            outbox.QueryDelay = TimeSpan.FromSeconds(1);
            outbox.DuplicateDetectionWindow = TimeSpan.FromDays(7);
        });
        registration.AddConfigureEndpointsCallback((context, _, endpoint) =>
        {
            endpoint.UseMessageRetry(retry =>
            {
                retry.Handle<NpgsqlException>(exception => exception.IsTransient);
                retry.Handle<DbUpdateConcurrencyException>();
                retry.Handle<DbUpdateException>(IsRetryablePersistenceFailure);
                retry.Intervals(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(500),
                    TimeSpan.FromSeconds(1));
            });
            endpoint.UseEntityFrameworkOutbox<OrderSagaDbContext>(context);
        });
    }

    /// <summary>
    /// Запускает сагу через RabbitMQ и фоновую доставку сохранённых таймаутов; схема должна быть подготовлена заранее.
    /// </summary>
    /// <param name="services">Коллекция регистрируемых зависимостей.</param>
    /// <param name="connectionString">Строка подключения PostgreSQL; не должна попадать в журналы.</param>
    /// <param name="rabbitMqAddress">Адрес RabbitMQ.</param>
    /// <param name="username">Имя пользователя RabbitMQ.</param>
    /// <param name="password">Пароль подключения; значение не журналируется.</param>
    /// <param name="options">Параметры контекста или выполнения процесса; <c>null</c> означает значения по умолчанию.</param>
    /// <returns>Та же коллекция зависимостей для продолжения регистрации.</returns>
    public static IServiceCollection AddOrderSaga(this IServiceCollection services, string connectionString,
        Uri rabbitMqAddress,
        string username, string password, OrderSagaOptions? options = null)
    {
        services.AddOrderSagaPersistence(connectionString, options);
        services.AddMassTransit(registration =>
        {
            registration.SetKebabCaseEndpointNameFormatter();
            registration.AddOrderSagaStateMachine();
            registration.UsingRabbitMq((context, bus) =>
            {
                bus.Host(rabbitMqAddress, host =>
                {
                    host.Username(username);
                    host.Password(password);
                });
                bus.ConfigureEndpoints(context);
            });
        });
        services.AddHostedService<OrderSagaTimeoutWorker>();
        return services;
    }

    /// <summary>
    /// Повторяет временные ошибки и гонки создания inbox/саги; бизнес-нарушения уникальности не повторяются.
    /// </summary>
    private static bool IsRetryablePersistenceFailure(DbUpdateException exception) =>
        exception.InnerException is NpgsqlException { IsTransient: true }
        || exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "AK_InboxState_MessageId_ConsumerId" or "PK_order_saga_states"
        };
}
