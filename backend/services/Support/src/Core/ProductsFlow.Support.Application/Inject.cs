using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Support.Application.Decorators;
using ProductsFlow.Support.Application.Intakes;
using ProductsFlow.Support.Application.Intakes.Commands;
using ProductsFlow.Support.Application.Telegram.Commands;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Application.Tickets.Commands;
using ProductsFlow.Support.Application.Tickets.Queries;

namespace ProductsFlow.Support.Application;

/// <summary>
/// Модульная регистрация прикладного CQRS-слоя <c>ProductsFlow.Support.Application</c> без <c>MediatR</c>
/// с 3-слойным конвейером декораторов <c>Scrutor</c> (<c>Logging → Metrics → Validation → Handler</c>)
/// и <c>Singleton</c>-валидаторами <c>FluentValidation</c>.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует базовую инфраструктуру прикладного слоя: <see cref="TimeProvider"/>,
    /// <see cref="SupportApplicationMetrics"/> и все <c>Singleton</c>-валидаторы <see cref="IValidator{T}"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<SupportApplicationMetrics>();

        if (!services.Any(descriptor => descriptor.ImplementationType == typeof(CreateSupportTicketCommandValidator)))
        {
            services.Scan(scan => scan
                .FromAssemblies(typeof(Inject).Assembly)
                .AddClasses(classes => classes.AssignableTo(typeof(IValidator<>)), publicOnly: false)
                .AsImplementedInterfaces()
                .WithSingletonLifetime());
        }

        return services;
    }

    /// <summary>
    /// Регистрирует CQRS-сценарии управления обращениями (5 команд и 3 запроса) с 3-слойным конвейером декораторов.
    /// Требует зарегистрированного <see cref="ISupportTicketStore"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportTicketUseCases(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSupportApplication();
        services.TryAddScoped<ReadSupportTickets>();
        services.TryAddScoped<ChangeSupportTicket>();

        services.AddTransient<ICommandHandler<CreateSupportTicketCommand, TicketDetail>, CreateSupportTicketCommandHandler>();
        services.AddTransient<ICommandHandler<AddTicketMessageCommand, SupportTicketView>, AddTicketMessageCommandHandler>();
        services.AddTransient<ICommandHandler<EditTicketMessageCommand, SupportTicketView>, EditTicketMessageCommandHandler>();
        services.AddTransient<ICommandHandler<DeleteTicketMessageCommand, SupportTicketView>, DeleteTicketMessageCommandHandler>();
        services.AddTransient<ICommandHandler<ChangeTicketStatusCommand, SupportTicketView>, ChangeTicketStatusCommandHandler>();

        services.AddTransient<IQueryHandler<GetSupportBoardQuery, IReadOnlyList<SupportTicketView>>, GetSupportBoardQueryHandler>();
        services.AddTransient<IQueryHandler<GetSupportHistoryQuery, TicketHistoryPage<SupportTicketView>>, GetSupportHistoryQueryHandler>();
        services.AddTransient<IQueryHandler<GetTicketDetailQuery, TicketDetail>, GetTicketDetailQueryHandler>();

        DecorateCommand<CreateSupportTicketCommand, TicketDetail>(services);
        DecorateCommand<AddTicketMessageCommand, SupportTicketView>(services);
        DecorateCommand<EditTicketMessageCommand, SupportTicketView>(services);
        DecorateCommand<DeleteTicketMessageCommand, SupportTicketView>(services);
        DecorateCommand<ChangeTicketStatusCommand, SupportTicketView>(services);

        DecorateQuery<GetSupportBoardQuery, IReadOnlyList<SupportTicketView>>(services);
        DecorateQuery<GetSupportHistoryQuery, TicketHistoryPage<SupportTicketView>>(services);
        DecorateQuery<GetTicketDetailQuery, TicketDetail>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует CQRS-сценарии приёма текстовых и голосовых обращений (intake) с 3-слойным конвейером декораторов.
    /// Требует зарегистрированного <see cref="ISupportIntake"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportIntakeUseCases(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSupportApplication();

        services.AddTransient<ICommandHandler<AcceptSupportIntakeCommand, SupportIntakeView>, AcceptSupportIntakeCommandHandler>();
        services.AddTransient<IQueryHandler<GetSupportIntakeQuery, SupportIntakeView>, GetSupportIntakeQueryHandler>();

        DecorateCommand<AcceptSupportIntakeCommand, SupportIntakeView>(services);
        DecorateQuery<GetSupportIntakeQuery, SupportIntakeView>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует CQRS-команду выдачи одноразового кода привязки Telegram с 3-слойным конвейером декораторов.
    /// Требует зарегистрированного <see cref="Telegram.ISupportTelegramGrants"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportTelegramUseCases(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSupportApplication();

        services.AddTransient<ICommandHandler<IssueTelegramGrantCommand, string>, IssueTelegramGrantCommandHandler>();
        DecorateCommand<IssueTelegramGrantCommand, string>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует все прикладные CQRS-срезы Support (Tickets, Intakes, Telegram Grants).
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportAllUseCases(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSupportTicketUseCases();
        services.AddSupportIntakeUseCases();
        services.AddSupportTelegramUseCases();
        return services;
    }

    private static void DecorateCommand<TCommand, TResponse>(IServiceCollection services)
        where TCommand : ICommand<TResponse>
    {
        services.Decorate<ICommandHandler<TCommand, TResponse>, ValidationCommandHandlerDecorator<TCommand, TResponse>>();
        services.Decorate<ICommandHandler<TCommand, TResponse>, MetricsCommandHandlerDecorator<TCommand, TResponse>>();
        services.Decorate<ICommandHandler<TCommand, TResponse>, LoggingCommandHandlerDecorator<TCommand, TResponse>>();
    }

    private static void DecorateQuery<TQuery, TResponse>(IServiceCollection services)
        where TQuery : IQuery<TResponse>
    {
        services.Decorate<IQueryHandler<TQuery, TResponse>, ValidationQueryHandlerDecorator<TQuery, TResponse>>();
        services.Decorate<IQueryHandler<TQuery, TResponse>, MetricsQueryHandlerDecorator<TQuery, TResponse>>();
        services.Decorate<IQueryHandler<TQuery, TResponse>, LoggingQueryHandlerDecorator<TQuery, TResponse>>();
    }
}
