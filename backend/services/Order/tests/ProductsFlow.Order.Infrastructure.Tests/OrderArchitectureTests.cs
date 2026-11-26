using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Cart.Commands;
using ProductsFlow.Order.Application.Cart.Queries;
using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Application.Orders.Commands;
using ProductsFlow.Order.Application.Orders.Queries;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.CatalogClient;
using ProductsFlow.Order.Host.Api;
using ProductsFlow.Order.Host.Api.Endpoints;
using ProductsFlow.Order.Host.Migrator;
using ProductsFlow.Order.Host.OutboxWorker;
using ProductsFlow.Order.Host.SagaWorker;
using ProductsFlow.Order.Messaging.Kafka;
using ProductsFlow.Order.Persistence.Postgres;
using ProductsFlow.Order.Sagas;

namespace ProductsFlow.Order.Infrastructure.Tests;

/// <summary>
/// Автоматические архитектурные тесты (Architecture Guardrails) микросервиса <c>Order</c>, запускаемые без Docker.
/// Защищают чистоту <c>Core</c>, изоляцию 4 хостов (<c>Api</c>, <c>Migrator</c>, <c>SagaWorker</c>, <c>OutboxWorker</c>),
/// совместимость воркеров с <c>dotnet/runtime:10.0</c> (<c>Observability.Core</c>), требования <c>sealed</c>,
/// отсутствие <see cref="IHttpContextAccessor"/> и валидность DI-графов всех хостов (<c>ValidateOnBuild</c>).
/// </summary>
public sealed class OrderArchitectureTests
{
    private static readonly Assembly DomainAssembly =
        typeof(global::ProductsFlow.Order.Domain.Aggregates.Order).Assembly;

    private static readonly Assembly ApplicationAssembly =
        typeof(global::ProductsFlow.Order.Application.Inject).Assembly;

    private static readonly Assembly PostgresAssembly =
        typeof(global::ProductsFlow.Order.Persistence.Postgres.Inject).Assembly;

    private static readonly Assembly CatalogClientAssembly =
        typeof(global::ProductsFlow.Order.CatalogClient.Inject).Assembly;

    private static readonly Assembly KafkaAssembly = typeof(global::ProductsFlow.Order.Messaging.Kafka.Inject).Assembly;
    private static readonly Assembly SagasAssembly = typeof(global::ProductsFlow.Order.Sagas.Inject).Assembly;
    private static readonly Assembly ApiAssembly = typeof(global::ProductsFlow.Order.Host.Api.Inject).Assembly;

    private static readonly Assembly
        MigratorAssembly = typeof(global::ProductsFlow.Order.Host.Migrator.Inject).Assembly;

    private static readonly Assembly OutboxWorkerAssembly =
        typeof(global::ProductsFlow.Order.Host.OutboxWorker.Inject).Assembly;

    private static readonly Assembly SagaWorkerAssembly =
        typeof(global::ProductsFlow.Order.Host.SagaWorker.Inject).Assembly;

    /// <summary>
    /// Проверяет, что <c>ProductsFlow.Order.Domain</c> не ссылается на инфраструктурные библиотеки,
    /// транспорт, DI, EF Core, MassTransit, Kafka, RabbitMQ, JSON и другие слои сервиса.
    /// </summary>
    [Fact]
    public void DomainAssemblyHasZeroInfrastructureOrFrameworkDependencies()
    {
        var referenced = GetReferencedAssemblyNames(DomainAssembly);
        string[] forbiddenPrefixes =
        [
            "Microsoft.EntityFrameworkCore",
            "Microsoft.AspNetCore",
            "Microsoft.Extensions.DependencyInjection",
            "Microsoft.Extensions.Configuration",
            "Microsoft.Extensions.Hosting",
            "Npgsql",
            "Dapper",
            "MassTransit",
            "RabbitMQ",
            "Confluent.Kafka",
            "ProductsFlow.Messaging.Kafka",
            "ProductsFlow.Messaging.RabbitMq",
            "System.Text.Json",
            "OpenTelemetry",
            "ProductsFlow.Order.Application",
            "ProductsFlow.Order.Infrastructure",
            "ProductsFlow.Order.Persistence",
            "ProductsFlow.Order.CatalogClient",
            "ProductsFlow.Order.Messaging",
            "ProductsFlow.Order.Sagas",
            "ProductsFlow.Order.Host",
            "ProductsFlow.Observability"
        ];

        AssertNoForbiddenReferences("ProductsFlow.Order.Domain", referenced, forbiddenPrefixes);
    }

    /// <summary>
    /// Проверяет, что <c>ProductsFlow.Order.Application</c> не ссылается на инфраструктурные адаптеры,
    /// ASP.NET Core, ORM, брокеры и OpenTelemetry SDK.
    /// </summary>
    [Fact]
    public void ApplicationAssemblyHasZeroInfrastructureOrTransportDependencies()
    {
        var referenced = GetReferencedAssemblyNames(ApplicationAssembly);
        string[] forbiddenPrefixes =
        [
            "Microsoft.EntityFrameworkCore",
            "Microsoft.AspNetCore",
            "Npgsql",
            "MassTransit",
            "RabbitMQ",
            "Confluent.Kafka",
            "ProductsFlow.Messaging.Kafka",
            "ProductsFlow.Messaging.RabbitMq",
            "System.Text.Json",
            "OpenTelemetry",
            "ProductsFlow.Order.Infrastructure",
            "ProductsFlow.Order.Persistence",
            "ProductsFlow.Order.CatalogClient",
            "ProductsFlow.Order.Messaging",
            "ProductsFlow.Order.Sagas",
            "ProductsFlow.Order.Host",
            "ProductsFlow.Observability"
        ];

        AssertNoForbiddenReferences("ProductsFlow.Order.Application", referenced, forbiddenPrefixes);
    }

    /// <summary>
    /// Проверяет, что не-веб хосты (<c>Host.Migrator</c>, <c>Host.OutboxWorker</c>, <c>Host.SagaWorker</c>)
    /// используют чистый <c>ProductsFlow.Observability.Core</c> без <c>Microsoft.AspNetCore</c>
    /// (совместимость с минимальным образом <c>dotnet/runtime:10.0</c>).
    /// </summary>
    [Fact]
    public void NonWebHostsUseObservabilityCoreWithoutAspNetCoreDependency()
    {
        foreach (var assembly in new[] { MigratorAssembly, OutboxWorkerAssembly, SagaWorkerAssembly })
        {
            var referenced = GetReferencedAssemblyNames(assembly);
            Assert.Contains("ProductsFlow.Observability.Core", referenced);
            Assert.DoesNotContain("ProductsFlow.Observability", referenced);
            AssertNoForbiddenReferences(assembly.GetName().Name!, referenced, ["Microsoft.AspNetCore"]);
        }
    }

    /// <summary>
    /// Проверяет изоляцию <c>Host.OutboxWorker</c> (PostgreSQL Outbox → Apache Kafka):
    /// без зависимостей от <c>Order.Sagas</c>, <c>MassTransit</c> и <c>RabbitMQ</c>.
    /// </summary>
    [Fact]
    public void HostOutboxWorkerIsIsolatedFromMassTransitAndRabbitMq()
    {
        var referenced = GetReferencedAssemblyNames(OutboxWorkerAssembly);
        AssertNoForbiddenReferences(
            "ProductsFlow.Order.Host.OutboxWorker",
            referenced,
            ["ProductsFlow.Order.Sagas", "MassTransit", "RabbitMQ", "Microsoft.AspNetCore"]);
    }

    /// <summary>
    /// Проверяет, что все <see cref="IEndpoint"/> в <c>Host.Api</c> и все классы <c>*Options</c> в Order
    /// объявлены как <c>sealed</c> для JIT-девиртуализации.
    /// </summary>
    [Fact]
    public void EndpointsAndOptionsAreSealed()
    {
        var nonSealedEndpoints = ApiAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false }
                           && typeof(IEndpoint).IsAssignableFrom(type)
                           && !type.IsSealed)
            .Select(type => type.FullName)
            .ToArray();
        Assert.Empty(nonSealedEndpoints);

        AssertNoForbiddenReferences("ProductsFlow.Order.Host.Api", GetReferencedAssemblyNames(ApiAssembly),
            ["FluentValidation"]);

        var endpointsWithHandle = ApiAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IEndpoint).IsAssignableFrom(type))
            .Where(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Any(method => string.Equals(method.Name, "Handle", StringComparison.Ordinal)))
            .Select(type => type.FullName)
            .ToArray();
        Assert.Empty(endpointsWithHandle);

        var optionAssemblies = new[]
        {
            PostgresAssembly,
            CatalogClientAssembly,
            KafkaAssembly,
            SagasAssembly,
            ApiAssembly,
            MigratorAssembly,
            OutboxWorkerAssembly,
            SagaWorkerAssembly
        };

        var nonSealedOptions = optionAssemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false }
                           && type.Name.EndsWith("Options", StringComparison.Ordinal)
                           && !type.IsSealed)
            .Select(type => type.FullName)
            .ToArray();
        Assert.Empty(nonSealedOptions);
    }

    /// <summary>
    /// Проверяет отсутствие <see cref="IHttpContextAccessor"/> (<c>AsyncLocal&lt;T&gt;</c>) во всех типах <c>Host.Api</c>.
    /// </summary>
    [Fact]
    public void HostApiDoesNotUseIHttpContextAccessor()
    {
        var offendingTypes = ApiAssembly.GetTypes()
            .Where(type =>
                type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .Any(ctor => ctor.GetParameters().Any(p => p.ParameterType == typeof(IHttpContextAccessor)))
                || type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                  BindingFlags.Static)
                    .Any(field => field.FieldType == typeof(IHttpContextAccessor)))
            .Select(type => type.FullName)
            .ToArray();

        Assert.Empty(offendingTypes);
    }

    /// <summary>
    /// Проверяет валидность DI-графов всех 4 целевых хостов <c>Order</c> с включёнными
    /// <c>ValidateScopes = true</c> и <c>ValidateOnBuild = true</c>.
    /// </summary>
    [Fact]
    public void AllFourOrderHostsValidateOnBuildWithPostgresAndKafkaConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OrderPostgres:ConnectionString"] =
                    "Host=localhost;Port=5432;Database=orders;Username=order_app;Password=secret",
                ["OrderCatalogClient:BaseAddress"] = "http://catalog-service:8000",
                ["OrderKafka:BootstrapServers"] = "kafka:9092",
                ["OrderApi:AllowLegacyIdentityTokens"] = "true",
                ["Identity:BaseAddress"] = "http://identity-api:8000",
                ["OrderMigrator:SagaConnectionString"] =
                    "Host=localhost;Port=5432;Database=orders;Username=order_migrator;Password=secret",
                ["OrderOutboxWorker:Enabled"] = "true",
                ["OrderSagaWorker:ConnectionString"] =
                    "Host=localhost;Port=5432;Database=orders;Username=order_saga;Password=secret",
                ["OrderSagaWorker:RabbitMqAddress"] = "amqp://rabbitmq:5672/",
                ["OrderSagaWorker:RabbitMqUsername"] = "guest",
                ["OrderSagaWorker:RabbitMqPassword"] = "guest"
            })
            .Build();

        var options = new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true };

        using (var apiProvider = new ServiceCollection()
                   .AddLogging()
                   .AddOrderApi(configuration)
                   .BuildServiceProvider(options))
        {
            Assert.NotNull(apiProvider.GetRequiredService<IOrderEventProducer>());
            Assert.NotNull(apiProvider.GetRequiredService<IOrderPostgresReadinessProbe>());
            Assert.Equal(9, apiProvider.GetServices<IEndpoint>().Count());
            Assert.NotNull(apiProvider.GetRequiredService<ICommandHandler<CheckoutCommand, OrderView>>());
            Assert.NotNull(apiProvider.GetRequiredService<IQueryHandler<GetCartQuery, CartView>>());
            Assert.NotNull(apiProvider.GetRequiredService<ICommandHandler<AddCartLineCommand, CartView>>());
            Assert.NotNull(apiProvider.GetRequiredService<ICommandHandler<UpdateCartLineQuantityCommand, CartView>>());
            Assert.NotNull(apiProvider.GetRequiredService<ICommandHandler<RemoveCartLineCommand>>());
            Assert.NotNull(apiProvider.GetRequiredService<IQueryHandler<GetOrderQuery, OrderView>>());
            Assert.NotNull(apiProvider.GetRequiredService<ICommandHandler<CancelOrderCommand, OrderView>>());
        }

        using (var migratorProvider = new ServiceCollection()
                   .AddLogging()
                   .AddOrderMigrator(configuration)
                   .BuildServiceProvider(options))
        {
            Assert.NotNull(migratorProvider.GetRequiredService<OrderMigrationRunner>());
        }

        using (var outboxProvider = new ServiceCollection()
                   .AddLogging()
                   .AddOrderOutboxWorker(configuration)
                   .BuildServiceProvider(options))
        {
            Assert.NotNull(outboxProvider.GetRequiredService<OrderOutboxWorker>());
        }

        using (var sagaProvider = new ServiceCollection()
                   .AddLogging()
                   .AddOrderSagaWorker(configuration)
                   .BuildServiceProvider(options))
        {
            Assert.NotNull(sagaProvider.GetRequiredService<OrderSagaOptions>());
        }
    }

    private static HashSet<string> GetReferencedAssemblyNames(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .ToHashSet(StringComparer.Ordinal);

    private static void AssertNoForbiddenReferences(
        string sourceAssemblyName,
        HashSet<string> referenced,
        IEnumerable<string> forbiddenPrefixes)
    {
        var violations = referenced
            .Where(reference => forbiddenPrefixes.Any(prefix => reference.StartsWith(prefix, StringComparison.Ordinal)))
            .OrderBy(reference => reference, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            violations.Length == 0,
            $"{sourceAssemblyName} has forbidden assembly references: {string.Join(", ", violations)}");
    }
}
