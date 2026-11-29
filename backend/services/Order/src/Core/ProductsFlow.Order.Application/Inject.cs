using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Authorization;
using ProductsFlow.Order.Application.Cart.Commands;
using ProductsFlow.Order.Application.Cart.Queries;
using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Application.Decorators;
using ProductsFlow.Order.Application.Orders.Commands;
using ProductsFlow.Order.Application.Orders.Queries;
using ProductsFlow.Order.Application.Sagas.Commands;
using ProductsFlow.Order.Application.Views;

namespace ProductsFlow.Order.Application;

/// <summary>
/// Модульная регистрация прикладного CQRS-слоя микросервиса Order и 3-слойного конвейера декораторов <c>Scrutor</c>
/// (<c>Logging → Metrics → Validation → Handler</c>) без <c>MediatR</c>.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует общую инфраструктуру прикладного слоя (метрики, авторизатор, мапперы, часы,
    /// все <c>Singleton</c>-валидаторы <c>FluentValidation</c>) и базовый сценарий оформления заказа (<see cref="CheckoutCommand"/>).
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <returns>Та же коллекция сервисов для продолжения конфигурации.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> равен <c>null</c>.</exception>
    public static IServiceCollection AddOrderApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AddOrderApplicationCore(services);

        services.AddTransient<ICommandHandler<CheckoutCommand, OrderView>, CheckoutCommandHandler>();
        services.AddTransient<ICommandHandler<CheckoutVersionedCommand, CheckoutExecutionResult>, CheckoutCommandHandler>();
        DecorateCommand<CheckoutCommand, OrderView>(services);
        DecorateCommand<CheckoutVersionedCommand, CheckoutExecutionResult>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует и декорирует сценарии управления серверной корзиной покупателя
    /// (<see cref="AddCartLineCommand"/>, <see cref="UpdateCartLineQuantityCommand"/>,
    /// <see cref="RemoveCartLineCommand"/>, <see cref="GetCartQuery"/>).
    /// Требует зарегистрированной <c>ICheckoutUnitOfWorkFactory</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> равен <c>null</c>.</exception>
    public static IServiceCollection AddOrderCartUseCases(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AddOrderApplicationCore(services);

        services.AddTransient<ICommandHandler<AddCartLineCommand, CartView>, AddCartLineCommandHandler>();
        services
            .AddTransient<ICommandHandler<UpdateCartLineQuantityCommand, CartView>,
                UpdateCartLineQuantityCommandHandler>();
        services.AddTransient<ICommandHandler<RemoveCartLineCommand>, RemoveCartLineCommandHandler>();
        services.AddTransient<IQueryHandler<GetCartQuery, CartView>, GetCartQueryHandler>();

        DecorateCommand<AddCartLineCommand, CartView>(services);
        DecorateCommand<UpdateCartLineQuantityCommand, CartView>(services);
        DecorateUnitCommand<RemoveCartLineCommand>(services);
        DecorateQuery<GetCartQuery, CartView>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует и декорирует сценарии чтения и отмены заказов (<see cref="GetOrderQuery"/>, <see cref="CancelOrderCommand"/>).
    /// Требует зарегистрированной <c>ICheckoutUnitOfWorkFactory</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> равен <c>null</c>.</exception>
    public static IServiceCollection AddOrderManagementUseCases(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AddOrderApplicationCore(services);

        services.AddTransient<IQueryHandler<GetOrderQuery, OrderView>, GetOrderQueryHandler>();
        services.AddTransient<ICommandHandler<CancelOrderCommand, OrderView>, CancelOrderCommandHandler>();
        services.AddTransient<IQueryHandler<GetCheckoutQuoteQuery, CheckoutQuoteView>, GetCheckoutQuoteQueryHandler>();
        services.AddTransient<IQueryHandler<GetCheckoutResultQuery, OrderView>, GetCheckoutResultQueryHandler>();

        DecorateQuery<GetOrderQuery, OrderView>(services);
        DecorateCommand<CancelOrderCommand, OrderView>(services);
        DecorateQuery<GetCheckoutQuoteQuery, CheckoutQuoteView>(services);
        DecorateQuery<GetCheckoutResultQuery, OrderView>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует и декорирует прикладные обработчики этапов оркестратора саги
    /// (резервирование, авторизация, выделение, списание с Kafka-ready <c>OrderCompleted</c> и освобождение резерва).
    /// Предназначен для <c>Host.SagaWorker</c> и требует <c>ICheckoutUnitOfWorkFactory</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей воркера саги.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> равен <c>null</c>.</exception>
    public static IServiceCollection AddOrderSagaCoordinationUseCases(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AddOrderApplicationCore(services);

        services
            .AddTransient<ICommandHandler<ApplyReservationResultCommand, OrderView>,
                ApplyReservationResultCommandHandler>();
        services
            .AddTransient<ICommandHandler<ApplyAuthorizationResultCommand, OrderView>,
                ApplyAuthorizationResultCommandHandler>();
        services
            .AddTransient<ICommandHandler<ApplyAllocationResultCommand, OrderView>,
                ApplyAllocationResultCommandHandler>();
        services
            .AddTransient<ICommandHandler<ApplyCaptureResultCommand, OrderView>, ApplyCaptureResultCommandHandler>();
        services
            .AddTransient<ICommandHandler<ApplyReservationReleaseCommand, OrderView>,
                ApplyReservationReleaseCommandHandler>();

        DecorateCommand<ApplyReservationResultCommand, OrderView>(services);
        DecorateCommand<ApplyAuthorizationResultCommand, OrderView>(services);
        DecorateCommand<ApplyAllocationResultCommand, OrderView>(services);
        DecorateCommand<ApplyCaptureResultCommand, OrderView>(services);
        DecorateCommand<ApplyReservationReleaseCommand, OrderView>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует все прикладные срезы Order (Checkout, Cart, Order Management и Saga Coordination).
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> равен <c>null</c>.</exception>
    public static IServiceCollection AddOrderAllUseCases(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOrderApplication();
        services.AddOrderCartUseCases();
        services.AddOrderManagementUseCases();
        services.AddOrderSagaCoordinationUseCases();
        return services;
    }

    private static void AddOrderApplicationCore(IServiceCollection services)
    {
        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<OrderApplicationMetrics>();
        services.TryAddSingleton<OrderAuthorizer>();
        services.TryAddSingleton<OrderViewMapper>();
        services.TryAddSingleton<CartViewMapper>();

        // Автоматическая регистрация валидаторов FluentValidation как Singleton (Expression Trees компилируются 1 раз).
        if (!services.Any(descriptor => descriptor.ImplementationType == typeof(CheckoutCommandValidator)))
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
        services
            .Decorate<ICommandHandler<TCommand, TResponse>, ValidationCommandHandlerDecorator<TCommand, TResponse>>();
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
