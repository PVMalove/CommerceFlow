using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Inventory.Application.Abstractions;
using ProductsFlow.Inventory.Application.Decorators;
using ProductsFlow.Inventory.Application.Projections;
using ProductsFlow.Inventory.Application.Queries;
using ProductsFlow.Inventory.Application.Reservations;
using ProductsFlow.Inventory.Application.Reservations.Expire;
using ProductsFlow.Inventory.Application.Stock;
using ProductsFlow.Inventory.Application.Stock.AdjustStock;
using ProductsFlow.Inventory.Application.Stock.CreateZero;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Inventory.Application;

/// <summary>
/// Модульная регистрация прикладного CQRS-слоя микросервиса Inventory без <c>MediatR</c>
/// с 3-слойным конвейером декораторов <c>Scrutor</c> (<c>Logging → Metrics → Validation → Handler</c>)
/// и <c>Singleton</c>-валидаторами <c>FluentValidation</c>.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует write-сценарии Inventory (корректировка, создание нулевого остатка, TTL-sweep
    /// и транзакционные обработчики саги) с 3-слойным конвейером декораторов.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="configure">Опциональная настройка TTL резерва.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventoryUseCases(
        this IServiceCollection services,
        Action<InventoryReservationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        AddInventoryApplicationCore(services);
        services.AddInventoryApplication(configure);

        services.AddTransient<ICommandHandler<AdjustInventoryStockCommand, InventoryView>, AdjustInventoryStockCommandHandler>();
        services.AddTransient<ICommandHandler<CreateZeroInventoryCommand, InventoryView>, CreateZeroInventoryCommandHandler>();
        services.AddTransient<ICommandHandler<ExpireReservationsCommand, ExpireReservationsResult>, ExpireReservationsCommandHandler>();

        DecorateCommand<AdjustInventoryStockCommand, InventoryView>(services);
        DecorateCommand<CreateZeroInventoryCommand, InventoryView>(services);
        DecorateCommand<ExpireReservationsCommand, ExpireReservationsResult>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует CQRS-запросы чтения проекций из <see cref="IInventoryReadModelReader"/> (MongoDB Read-Model БД).
    /// Предназначен для <c>Host.Api</c>; не требует PostgreSQL Write DB.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventoryReadQueries(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AddInventoryApplicationCore(services);

        services.AddTransient<IQueryHandler<GetInventoryStockQuery, InventoryStockReadView>, GetInventoryStockQueryHandler>();
        services.AddTransient<IQueryHandler<GetReservationByOrderQuery, InventoryReservationReadView>, GetReservationByOrderQueryHandler>();

        DecorateQuery<GetInventoryStockQuery, InventoryStockReadView>(services);
        DecorateQuery<GetReservationByOrderQuery, InventoryReservationReadView>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует CQRS-проекторы обновления документных проекций в <see cref="IInventoryReadModelProjector"/> (MongoDB).
    /// Предназначен для <c>Host.ReadModelWorker</c>; полностью изолирован от PostgreSQL Write DB.
    /// </summary>
    /// <param name="services">Контейнер зависимостей воркера проекций.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventoryReadModelProjections(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AddInventoryApplicationCore(services);

        services.AddTransient<ICommandHandler<ProjectInventoryStockCommand>, ProjectInventoryStockCommandHandler>();
        services.AddTransient<ICommandHandler<ProjectInventoryReservationCommand>, ProjectInventoryReservationCommandHandler>();

        DecorateUnitCommand<ProjectInventoryStockCommand>(services);
        DecorateUnitCommand<ProjectInventoryReservationCommand>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует все прикладные срезы Inventory (Write, Read Queries и Read-Model Projections).
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configure">Опциональная настройка TTL резерва.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventoryAllUseCases(
        this IServiceCollection services,
        Action<InventoryReservationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddInventoryUseCases(configure);
        services.AddInventoryReadQueries();
        services.AddInventoryReadModelProjections();
        return services;
    }

    private static void AddInventoryApplicationCore(IServiceCollection services)
    {
        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<InventoryApplicationMetrics>();

        if (!services.Any(descriptor => descriptor.ImplementationType == typeof(AdjustInventoryStockCommandValidator)))
        {
            services.Scan(scan => scan
                .FromAssemblies(typeof(Inject).Assembly)
                .AddClasses(classes => classes.AssignableTo(typeof(IValidator<>)), publicOnly: false)
                .AsImplementedInterfaces()
                .WithSingletonLifetime());
        }
    }

    private static void DecorateCommand<TCommand, TResponse>(IServiceCollection services)
        where TCommand : ICommand<TResponse>
    {
        services.Decorate<ICommandHandler<TCommand, TResponse>, ValidationCommandHandlerDecorator<TCommand, TResponse>>();
        services.Decorate<ICommandHandler<TCommand, TResponse>, MetricsCommandHandlerDecorator<TCommand, TResponse>>();
        services.Decorate<ICommandHandler<TCommand, TResponse>, LoggingCommandHandlerDecorator<TCommand, TResponse>>();
    }

    private static void DecorateUnitCommand<TCommand>(IServiceCollection services)
        where TCommand : ICommand
    {
        services.Decorate<ICommandHandler<TCommand>, ValidationUnitCommandHandlerDecorator<TCommand>>();
        services.Decorate<ICommandHandler<TCommand>, MetricsUnitCommandHandlerDecorator<TCommand>>();
        services.Decorate<ICommandHandler<TCommand>, LoggingUnitCommandHandlerDecorator<TCommand>>();
    }

    private static void DecorateQuery<TQuery, TResponse>(IServiceCollection services)
        where TQuery : IQuery<TResponse>
    {
        services.Decorate<IQueryHandler<TQuery, TResponse>, ValidationQueryHandlerDecorator<TQuery, TResponse>>();
        services.Decorate<IQueryHandler<TQuery, TResponse>, MetricsQueryHandlerDecorator<TQuery, TResponse>>();
        services.Decorate<IQueryHandler<TQuery, TResponse>, LoggingQueryHandlerDecorator<TQuery, TResponse>>();
    }
}
