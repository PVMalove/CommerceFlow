using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Decorators;
using ProductsFlow.Catalog.Application.Images;
using ProductsFlow.Catalog.Application.Images.Commands;
using ProductsFlow.Catalog.Application.Images.Queries;
using ProductsFlow.Catalog.Application.OwnerProjection;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Commands;
using ProductsFlow.Catalog.Application.Products.Queries;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Application.ReadModels.Projections;
using ProductsFlow.Catalog.Application.ReadModels.Queries;
using ProductsFlow.Catalog.Application.Search.Queries;
using ProductsFlow.Catalog.Domain.Services;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Application;

/// <summary>
/// Регистрирует прикладные и доменные сервисы Catalog, обработчики CQRS и 3-слойный конвейер декораторов Scrutor
/// (<c>Logging → Metrics → Validation → Handler</c>) без MediatR.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует базовые доменные политики, валидаторы, обработчики команд/запросов товаров, проекцию владельцев
    /// и полный 3-слойный конвейер декораторов Scrutor.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <returns>Та же коллекция для последующей регистрации инфраструктурных адаптеров.</returns>
    public static IServiceCollection AddCatalogApplication(this IServiceCollection services)
    {
        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<CatalogApplicationMetrics>();
        services.TryAddSingleton<ProductStateEvolver>();
        services.TryAddSingleton<ProductVisibilityPolicy>();
        services.TryAddSingleton<CheckoutEligibilityPolicy>();
        services.TryAddSingleton<ICatalogCursorCodec, CatalogCursorCodec>();
        services.TryAddSingleton<ISearchCursorCodec, SearchCursorCodec>();
        services.TryAddSingleton<ProductViewMapper>();
        services.TryAddSingleton<CheckoutPriceConverter>();
        services.TryAddSingleton<IdentityEventParser>();
        services.TryAddTransient<ProductAuthorizer>();

        // Автоматическая регистрация валидаторов FluentValidation через Scrutor как Singleton:
        // AbstractValidator<T> компилирует Expression Trees один раз в конструкторе (Transient/Scoped убивал бы CPU/GC).
        services.Scan(scan => scan
            .FromAssemblies(typeof(Inject).Assembly)
            .AddClasses(classes => classes.AssignableTo(typeof(IValidator<>)), publicOnly: false)
            .AsImplementedInterfaces()
            .WithSingletonLifetime());

        // Базовые команды и запросы Catalog (не требуют MinIO/OpenSearch/ReadModel БД).
        services.AddTransient<ICommandHandler<CreateProductCommand, ProductView>, CreateProductCommandHandler>();
        services.AddTransient<ICommandHandler<UpdateProductCommand, ProductView>, UpdateProductCommandHandler>();
        services.AddTransient<ICommandHandler<ActivateProductCommand, ProductView>, ActivateProductCommandHandler>();
        services
            .AddTransient<ICommandHandler<DeactivateProductCommand, ProductView>, DeactivateProductCommandHandler>();
        services.AddTransient<ICommandHandler<DeleteProductCommand>, DeleteProductCommandHandler>();
        services.AddTransient<ICommandHandler<ApplyIdentityEventCommand>, ApplyIdentityEventHandler>();

        services.AddTransient<IQueryHandler<GetProductQuery, ProductView>, GetProductQueryHandler>();
        services.AddTransient<IQueryHandler<ListProductsQuery, Page<ProductView>>, ListProductsQueryHandler>();
        services
            .AddTransient<IQueryHandler<GetProductAuditQuery, IReadOnlyList<ProductAuditEntry>>,
                GetProductAuditQueryHandler>();
        services.AddTransient<IQueryHandler<GetCheckoutQuoteQuery, CheckoutQuoteView>, GetCheckoutQuoteQueryHandler>();
        services.AddTransient<IQueryHandler<GetCheckoutQuotesBatchQuery, IReadOnlyList<CheckoutQuoteView>>,
            GetCheckoutQuotesBatchQueryHandler>();

        // Open-generic конвейер Scrutor: порядок Decorate идёт изнутри наружу →
        // итоговый порядок выполнения: Logging → Metrics → Validation → Handler.
        services.Decorate(typeof(ICommandHandler<,>), typeof(ValidationCommandHandlerDecorator<,>));
        services.Decorate(typeof(ICommandHandler<,>), typeof(MetricsCommandHandlerDecorator<,>));
        services.Decorate(typeof(ICommandHandler<,>), typeof(LoggingCommandHandlerDecorator<,>));

        services.Decorate(typeof(ICommandHandler<>), typeof(ValidationUnitCommandHandlerDecorator<>));
        services.Decorate(typeof(ICommandHandler<>), typeof(MetricsUnitCommandHandlerDecorator<>));
        services.Decorate(typeof(ICommandHandler<>), typeof(LoggingUnitCommandHandlerDecorator<>));

        services.Decorate(typeof(IQueryHandler<,>), typeof(ValidationQueryHandlerDecorator<,>));
        services.Decorate(typeof(IQueryHandler<,>), typeof(MetricsQueryHandlerDecorator<,>));
        services.Decorate(typeof(IQueryHandler<,>), typeof(LoggingQueryHandlerDecorator<,>));

        return services;
    }

    /// <summary>
    /// Регистрирует только сценарий проекции владельца для изолированного воркера <c>Host.OwnerWorker</c>
    /// без зависимости от HTTP-клиента Identity, MinIO и OpenSearch.
    /// </summary>
    /// <param name="services">Контейнер отдельного worker.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogOwnerProjection(this IServiceCollection services)
    {
        services.AddLogging();
        services.TryAddSingleton<CatalogApplicationMetrics>();
        services.TryAddSingleton<IdentityEventParser>();
        services.AddTransient<ICommandHandler<ApplyIdentityEventCommand>, ApplyIdentityEventHandler>();
        DecorateUnitCommand<ApplyIdentityEventCommand>(services);
        return services;
    }

    /// <summary>
    /// Регистрирует сценарии управления изображениями (S3/MinIO) и батчевый <see cref="ProductImageUrlAttacher"/>.
    /// Требует зарегистрированных <c>IProductImageStorage</c> и <c>IProductImageUrlBuilder</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configureOptions">Опциональная настройка бакета и срока жизни presigned URL.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogImageUseCases(
        this IServiceCollection services,
        Action<ProductImageStorageOptions>? configureOptions = null)
    {
        services.AddLogging();
        services.TryAddSingleton<CatalogApplicationMetrics>();
        services.TryAddEnumerable(ServiceDescriptor
            .Singleton<IValidator<UpsertProductImageCommand>, UpsertProductImageCommandValidator>());
        services.TryAddTransient<ProductImageUrlAttacher>();
        ConfigureImageStorageOptions(services, configureOptions);

        services
            .AddTransient<ICommandHandler<UpsertProductImageCommand, ProductImageMutationView>,
                UpsertProductImageCommandHandler>();
        services.AddTransient<ICommandHandler<DeleteProductImageCommand>, DeleteProductImageCommandHandler>();
        services.AddTransient<IQueryHandler<GetProductImageQuery, ProductImageView>, GetProductImageQueryHandler>();

        DecorateCommand<UpsertProductImageCommand, ProductImageMutationView>(services);
        DecorateUnitCommand<DeleteProductImageCommand>(services);
        DecorateQuery<GetProductImageQuery, ProductImageView>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует сценарий публичного поиска OpenSearch с батчевым обогащением ссылок изображений.
    /// Требует зарегистрированных <c>IProductSearchReader</c>, <c>IProductImageReader</c> и <c>IProductImageUrlBuilder</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configureOptions">Опциональная настройка бакета и срока жизни presigned URL.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogSearchUseCases(
        this IServiceCollection services,
        Action<ProductImageStorageOptions>? configureOptions = null)
    {
        services.AddLogging();
        services.TryAddSingleton<CatalogApplicationMetrics>();
        services.TryAddSingleton<ISearchCursorCodec, SearchCursorCodec>();
        services.TryAddEnumerable(ServiceDescriptor
            .Singleton<IValidator<SearchProductsQuery>, SearchProductsQueryValidator>());
        services.TryAddTransient<ProductImageUrlAttacher>();
        ConfigureImageStorageOptions(services, configureOptions);

        services.AddTransient<IQueryHandler<SearchProductsQuery, Page<ProductView>>, SearchProductsQueryHandler>();
        DecorateQuery<SearchProductsQuery, Page<ProductView>>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует сценарии чтения и проекции выделенной кросс-сервисной PostgreSQL Read-Model БД
    /// (<c>Catalog</c> + <c>Identity</c> + <c>Inventory</c> + <c>Order</c>).
    /// Требует зарегистрированных <c>ICatalogProductCardReader</c>, <c>ICatalogProductCardProjector</c> и <c>IIdentityGateway</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configureOptions">Опциональная настройка бакета и срока жизни presigned URL.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogReadModelUseCases(
        this IServiceCollection services,
        Action<ProductImageStorageOptions>? configureOptions = null)
    {
        services.AddLogging();
        services.TryAddSingleton<CatalogApplicationMetrics>();
        services.TryAddSingleton<ProductVisibilityPolicy>();
        services.TryAddTransient<ProductAuthorizer>();
        services.TryAddEnumerable(ServiceDescriptor
            .Singleton<IValidator<ListProductCardsQuery>, ListProductCardsQueryValidator>());
        ConfigureImageStorageOptions(services, configureOptions);

        services.AddTransient<IQueryHandler<GetProductCardQuery, CatalogProductCardView>, GetProductCardQueryHandler>();
        services
            .AddTransient<IQueryHandler<ListProductCardsQuery, Page<CatalogProductCardView>>,
                ListProductCardsQueryHandler>();
        services
            .AddTransient<ICommandHandler<ProjectProductCatalogSnapshotCommand>,
                ProjectProductCatalogSnapshotCommandHandler>();
        services.AddTransient<ICommandHandler<ProjectInventoryStockCommand>, ProjectInventoryStockCommandHandler>();
        services.AddTransient<ICommandHandler<ProjectOrderSalesCommand>, ProjectOrderSalesCommandHandler>();

        DecorateQuery<GetProductCardQuery, CatalogProductCardView>(services);
        DecorateQuery<ListProductCardsQuery, Page<CatalogProductCardView>>(services);
        DecorateUnitCommand<ProjectProductCatalogSnapshotCommand>(services);
        DecorateUnitCommand<ProjectInventoryStockCommand>(services);
        DecorateUnitCommand<ProjectOrderSalesCommand>(services);

        return services;
    }

    /// <summary>
    /// Регистрирует только команды асинхронной проекции в выделенную PostgreSQL Read-Model БД
    /// для изолированного 6-го хоста <c>Host.ReadModelWorker</c> (без зависимости от HTTP Identity, MinIO и OpenSearch).
    /// </summary>
    /// <param name="services">Контейнер отдельного worker.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogReadModelProjections(this IServiceCollection services)
    {
        services.AddLogging();
        services.TryAddSingleton<CatalogApplicationMetrics>();
        services.TryAddSingleton<IdentityEventParser>();

        services
            .AddTransient<ICommandHandler<ProjectProductCatalogSnapshotCommand>,
                ProjectProductCatalogSnapshotCommandHandler>();
        services.AddTransient<ICommandHandler<ProjectInventoryStockCommand>, ProjectInventoryStockCommandHandler>();
        services.AddTransient<ICommandHandler<ProjectOrderSalesCommand>, ProjectOrderSalesCommandHandler>();

        DecorateUnitCommand<ProjectProductCatalogSnapshotCommand>(services);
        DecorateUnitCommand<ProjectInventoryStockCommand>(services);
        DecorateUnitCommand<ProjectOrderSalesCommand>(services);

        return services;
    }

    private static void ConfigureImageStorageOptions(
        IServiceCollection services,
        Action<ProductImageStorageOptions>? configureOptions)
    {
        var optionsBuilder = services
            .AddOptions<ProductImageStorageOptions>()
            .ValidateDataAnnotations()
            .ValidateOnStart();
        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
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
