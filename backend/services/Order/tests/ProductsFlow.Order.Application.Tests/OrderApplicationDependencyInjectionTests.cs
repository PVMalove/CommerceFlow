using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Cart.Commands;
using ProductsFlow.Order.Application.Cart.Queries;
using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Application.Decorators;
using ProductsFlow.Order.Application.Orders.Commands;
using ProductsFlow.Order.Application.Orders.Queries;
using ProductsFlow.Order.Application.Sagas.Commands;
using ProductsFlow.Order.Application.Tests.Fakes;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.UnitOfWork;

namespace ProductsFlow.Order.Application.Tests;

/// <summary>
/// Модульные проверки DI-регистрации, декорирования конвейера Scrutor, времени жизни валидаторов
/// и чистоты зависимостей <c>ProductsFlow.Order.Application</c>.
/// </summary>
public sealed class OrderApplicationDependencyInjectionTests
{
    /// <summary>
    /// Проверяет, что <see cref="Inject.AddOrderApplication"/> регистрирует декорированный
    /// <see cref="ICommandHandler{TCommand, TResponse}"/> для <see cref="CheckoutCommand"/>
    /// с прохождением строгого <c>ValidateScopes</c> и <c>ValidateOnBuild</c>.
    /// </summary>
    [Fact]
    public void AddOrderApplicationRegistersDecoratedCheckoutHandlerAndPassesValidateOnBuild()
    {
        var harness = new InMemoryOrderApplicationHarness();
        var services = new ServiceCollection();
        services.AddSingleton<ICheckoutQuoteProvider>(harness);
        services.AddSingleton<ICheckoutTransactionFactory>(harness);
        services.AddOrderApplication();

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        Assert.NotNull(provider.GetRequiredService<TimeProvider>());
        Assert.NotNull(provider.GetRequiredService<OrderApplicationMetrics>());

        var checkoutHandler = provider.GetRequiredService<ICommandHandler<CheckoutCommand, OrderView>>();
        Assert.IsType<LoggingCommandHandlerDecorator<CheckoutCommand, OrderView>>(checkoutHandler);

        var validatorDescriptor = Assert.Single(
            services,
            descriptor => descriptor.ServiceType == typeof(IValidator<CheckoutCommand>));
        Assert.Equal(ServiceLifetime.Singleton, validatorDescriptor.Lifetime);
    }

    /// <summary>
    /// Проверяет, что <see cref="Inject.AddOrderAllUseCases"/> регистрирует все 12 CQRS-обработчиков
    /// (Checkout, Cart, Orders, Saga Coordination) с декорированием Scrutor и проходит <c>ValidateOnBuild</c>.
    /// </summary>
    [Fact]
    public void AddOrderAllUseCasesRegistersAllSlicesWithScrutorDecoratorsAndSingletonValidators()
    {
        var harness = new InMemoryOrderApplicationHarness();
        var services = new ServiceCollection();
        services.AddSingleton<ICheckoutQuoteProvider>(harness);
        services.AddSingleton<ICheckoutTransactionFactory>(harness);
        services.AddSingleton<ICheckoutUnitOfWorkFactory>(harness);
        services.AddOrderAllUseCases();

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        Assert.IsType<LoggingCommandHandlerDecorator<CheckoutCommand, OrderView>>(
            provider.GetRequiredService<ICommandHandler<CheckoutCommand, OrderView>>());
        Assert.IsType<LoggingCommandHandlerDecorator<AddCartLineCommand, CartView>>(
            provider.GetRequiredService<ICommandHandler<AddCartLineCommand, CartView>>());
        Assert.IsType<LoggingCommandHandlerDecorator<UpdateCartLineQuantityCommand, CartView>>(
            provider.GetRequiredService<ICommandHandler<UpdateCartLineQuantityCommand, CartView>>());
        Assert.IsType<LoggingUnitCommandHandlerDecorator<RemoveCartLineCommand>>(
            provider.GetRequiredService<ICommandHandler<RemoveCartLineCommand>>());
        Assert.IsType<LoggingQueryHandlerDecorator<GetCartQuery, CartView>>(
            provider.GetRequiredService<IQueryHandler<GetCartQuery, CartView>>());
        Assert.IsType<LoggingQueryHandlerDecorator<GetOrderQuery, OrderView>>(
            provider.GetRequiredService<IQueryHandler<GetOrderQuery, OrderView>>());
        Assert.IsType<LoggingCommandHandlerDecorator<CancelOrderCommand, OrderView>>(
            provider.GetRequiredService<ICommandHandler<CancelOrderCommand, OrderView>>());
        Assert.IsType<LoggingCommandHandlerDecorator<CheckoutVersionedCommand, CheckoutExecutionResult>>(
            provider.GetRequiredService<ICommandHandler<CheckoutVersionedCommand, CheckoutExecutionResult>>());
        Assert.IsType<LoggingQueryHandlerDecorator<GetCheckoutQuoteQuery, CheckoutQuoteView>>(
            provider.GetRequiredService<IQueryHandler<GetCheckoutQuoteQuery, CheckoutQuoteView>>());
        Assert.IsType<LoggingQueryHandlerDecorator<GetCheckoutResultQuery, OrderView>>(
            provider.GetRequiredService<IQueryHandler<GetCheckoutResultQuery, OrderView>>());
        Assert.IsType<LoggingCommandHandlerDecorator<ApplyReservationResultCommand, OrderView>>(
            provider.GetRequiredService<ICommandHandler<ApplyReservationResultCommand, OrderView>>());
        Assert.IsType<LoggingCommandHandlerDecorator<ApplyAuthorizationResultCommand, OrderView>>(
            provider.GetRequiredService<ICommandHandler<ApplyAuthorizationResultCommand, OrderView>>());
        Assert.IsType<LoggingCommandHandlerDecorator<ApplyAllocationResultCommand, OrderView>>(
            provider.GetRequiredService<ICommandHandler<ApplyAllocationResultCommand, OrderView>>());
        Assert.IsType<LoggingCommandHandlerDecorator<ApplyCaptureResultCommand, OrderView>>(
            provider.GetRequiredService<ICommandHandler<ApplyCaptureResultCommand, OrderView>>());
        Assert.IsType<LoggingCommandHandlerDecorator<ApplyReservationReleaseCommand, OrderView>>(
            provider.GetRequiredService<ICommandHandler<ApplyReservationReleaseCommand, OrderView>>());

        var validatorDescriptors = services
            .Where(descriptor => descriptor.ServiceType.IsGenericType
                                 && descriptor.ServiceType.GetGenericTypeDefinition() == typeof(IValidator<>))
            .ToArray();
        Assert.Equal(13, validatorDescriptors.Length);
        Assert.All(validatorDescriptors, descriptor => Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime));
    }

    /// <summary>
    /// Проверяет, что сборка <c>ProductsFlow.Order.Application</c> не зависит от инфраструктурных адаптеров,
    /// ORM, <c>MediatR</c> и транспортных библиотек.
    /// </summary>
    [Fact]
    public void ApplicationAssemblyDoesNotReferenceInfrastructureMediatROrTransportAssemblies()
    {
        var referenced = typeof(Inject).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .ToArray();

        string[] forbiddenPrefixes =
        [
            "MediatR",
            "Microsoft.EntityFrameworkCore",
            "Microsoft.AspNetCore",
            "Npgsql",
            "MassTransit",
            "RabbitMQ",
            "Confluent.Kafka",
            "ProductsFlow.Order.Infrastructure",
            "ProductsFlow.Order.Persistence",
            "ProductsFlow.Order.CatalogClient",
            "ProductsFlow.Order.Messaging",
            "ProductsFlow.Order.Sagas",
            "ProductsFlow.Order.Host"
        ];

        var violations = referenced
            .Where(name => forbiddenPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
            .ToArray();

        Assert.Empty(violations);
    }
}
