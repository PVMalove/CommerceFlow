using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Inventory.Host.Api;
using ProductsFlow.Inventory.Host.Api.Endpoints;
using ProductsFlow.Inventory.Host.Migrator;
using ProductsFlow.Inventory.Host.OutboxWorker;
using ProductsFlow.Inventory.Host.ReadModelWorker;
using ProductsFlow.Inventory.Host.SagaWorker;
using ProductsFlow.Inventory.Messaging.Kafka;
using ProductsFlow.Inventory.Persistence.Postgres;
using ProductsFlow.Inventory.ReadModel.MongoDb;

namespace ProductsFlow.Inventory.Infrastructure.Tests;

/// <summary>
/// Архитектурные стражи (Architecture Guardrails) микросервиса <c>Inventory</c> (запускаются без Docker):
/// проверяют чистоту <c>Core</c>, полиглотное CQRS-разделение (PostgreSQL Write DB vs MongoDB Read-Model DB),
/// изоляцию 5 хостов (<c>Api</c>, <c>Migrator</c>, <c>SagaWorker</c>, <c>OutboxWorker</c>, <c>ReadModelWorker</c>),
/// совместимость 4 воркеров с <c>dotnet/runtime:10.0</c> (<c>Observability.Core</c>) и <c>ValidateOnBuild = true</c>.
/// </summary>
public sealed class InventoryArchitectureTests
{
    private static readonly Assembly DomainAssembly = typeof(global::ProductsFlow.Inventory.Domain.Aggregates.Inventory).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(global::ProductsFlow.Inventory.Application.Inject).Assembly;
    private static readonly Assembly PostgresAssembly = typeof(global::ProductsFlow.Inventory.Persistence.Postgres.Inject).Assembly;
    private static readonly Assembly MongoAssembly = typeof(global::ProductsFlow.Inventory.ReadModel.MongoDb.Inject).Assembly;
    private static readonly Assembly KafkaAssembly = typeof(global::ProductsFlow.Inventory.Messaging.Kafka.Inject).Assembly;
    private static readonly Assembly SagasAssembly = typeof(global::ProductsFlow.Inventory.Sagas.Inject).Assembly;
    private static readonly Assembly ApiAssembly = typeof(global::ProductsFlow.Inventory.Host.Api.Inject).Assembly;
    private static readonly Assembly MigratorAssembly = typeof(global::ProductsFlow.Inventory.Host.Migrator.Inject).Assembly;
    private static readonly Assembly SagaWorkerAssembly = typeof(global::ProductsFlow.Inventory.Host.SagaWorker.Inject).Assembly;
    private static readonly Assembly OutboxWorkerAssembly = typeof(global::ProductsFlow.Inventory.Host.OutboxWorker.Inject).Assembly;
    private static readonly Assembly ReadModelWorkerAssembly = typeof(global::ProductsFlow.Inventory.Host.ReadModelWorker.Inject).Assembly;

    /// <summary>
    /// Проверяет, что <c>ProductsFlow.Inventory.Domain</c> ссылается только на <c>Kernel.Domain</c>
    /// и не зависит от EF Core, Npgsql, MongoDB, Kafka, MassTransit, ASP.NET Core и DI.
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
            "MongoDB",
            "MassTransit",
            "RabbitMQ",
            "Confluent.Kafka",
            "ProductsFlow.Messaging.Kafka",
            "ProductsFlow.Messaging.RabbitMq",
            "System.Text.Json",
            "OpenTelemetry",
            "ProductsFlow.Inventory.Application",
            "ProductsFlow.Inventory.Infrastructure",
            "ProductsFlow.Inventory.Persistence",
            "ProductsFlow.Inventory.ReadModel",
            "ProductsFlow.Inventory.Messaging",
            "ProductsFlow.Inventory.Sagas",
            "ProductsFlow.Inventory.Host",
            "ProductsFlow.Observability"
        ];

        AssertNoForbiddenReferences("ProductsFlow.Inventory.Domain", referenced, forbiddenPrefixes);
    }

    /// <summary>
    /// Проверяет, что <c>ProductsFlow.Inventory.Application</c> не зависит от инфраструктурных адаптеров и хостов.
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
            "MongoDB",
            "MassTransit",
            "RabbitMQ",
            "Confluent.Kafka",
            "ProductsFlow.Messaging.Kafka",
            "ProductsFlow.Messaging.RabbitMq",
            "System.Text.Json",
            "OpenTelemetry",
            "ProductsFlow.Inventory.Infrastructure",
            "ProductsFlow.Inventory.Persistence",
            "ProductsFlow.Inventory.ReadModel",
            "ProductsFlow.Inventory.Messaging",
            "ProductsFlow.Inventory.Sagas",
            "ProductsFlow.Inventory.Host",
            "ProductsFlow.Observability"
        ];

        AssertNoForbiddenReferences("ProductsFlow.Inventory.Application", referenced, forbiddenPrefixes);
    }

    /// <summary>
    /// Проверяет, что 4 не-веб хоста используют чистый <c>ProductsFlow.Observability.Core</c>
    /// без <c>Microsoft.AspNetCore</c> (совместимость с минимальным <c>dotnet/runtime:10.0</c>).
    /// </summary>
    [Fact]
    public void NonWebHostsUseObservabilityCoreWithoutAspNetCoreDependency()
    {
        foreach (var assembly in new[] { MigratorAssembly, SagaWorkerAssembly, OutboxWorkerAssembly, ReadModelWorkerAssembly })
        {
            var referenced = GetReferencedAssemblyNames(assembly);
            Assert.Contains("ProductsFlow.Observability.Core", referenced);
            Assert.DoesNotContain("ProductsFlow.Observability", referenced);
            AssertNoForbiddenReferences(assembly.GetName().Name!, referenced, ["Microsoft.AspNetCore"]);
        }
    }

    /// <summary>
    /// Проверяет изоляцию Bulkhead Pattern:
    /// <c>Host.OutboxWorker</c> изолирован от MassTransit/RabbitMQ/MongoDB;
    /// <c>Host.ReadModelWorker</c> изолирован от PostgreSQL Write DB/MassTransit/RabbitMQ;
    /// <c>Inventory.Messaging.Kafka</c> опирается на общую <c>ProductsFlow.Messaging.Kafka</c>.
    /// </summary>
    [Fact]
    public void WorkersEnforceCqrsAndTransportBulkheadIsolation()
    {
        var outboxRefs = GetReferencedAssemblyNames(OutboxWorkerAssembly);
        AssertNoForbiddenReferences("ProductsFlow.Inventory.Host.OutboxWorker", outboxRefs,
            ["MassTransit", "RabbitMQ", "ProductsFlow.Inventory.Sagas", "ProductsFlow.Inventory.ReadModel"]);

        var readModelRefs = GetReferencedAssemblyNames(ReadModelWorkerAssembly);
        AssertNoForbiddenReferences("ProductsFlow.Inventory.Host.ReadModelWorker", readModelRefs,
            ["MassTransit", "RabbitMQ", "Npgsql", "ProductsFlow.Inventory.Sagas", "ProductsFlow.Inventory.Infrastructure", "ProductsFlow.Inventory.Persistence"]);

        var kafkaRefs = GetReferencedAssemblyNames(KafkaAssembly);
        Assert.Contains("ProductsFlow.Messaging.Kafka", kafkaRefs);

        var apiRefs = GetReferencedAssemblyNames(ApiAssembly);
        AssertNoForbiddenReferences("ProductsFlow.Inventory.Host.Api", apiRefs, ["FluentValidation"]);

        _ = PostgresAssembly;
        _ = MongoAssembly;
        _ = SagasAssembly;
    }

    /// <summary>
    /// Проверяет целостность DI-графов всех 5 хостов Inventory через <c>ValidateOnBuild = true</c> и <c>ValidateScopes = true</c>.
    /// </summary>
    [Fact]
    public void AllFiveHostsPassServiceProviderValidateOnBuildAndValidateScopes()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["InventoryPostgres:ConnectionString"] = "Host=localhost;Database=productsflow_inventory;Username=postgres",
                ["InventoryMongo:ConnectionString"] = "mongodb://localhost:27017",
                ["InventoryMongo:DatabaseName"] = "productsflow_inventory_read",
                ["InventoryKafka:BootstrapServers"] = "localhost:9092",
                ["InventorySagaWorker:RabbitMqAddress"] = "amqp://localhost:5672/",
                ["InventorySagaWorker:RabbitMqUsername"] = "guest",
                ["InventorySagaWorker:RabbitMqPassword"] = "guest",
                ["Observability:OtlpEndpoint"] = string.Empty,
                ["Observability:PrometheusEnabled"] = "false"
            })
            .Build();

        ValidateHostGraph(services => services.AddInventoryApi(configuration));
        ValidateHostGraph(services => services.AddInventoryMigrator(configuration));
        ValidateHostGraph(services => services.AddInventorySagaWorker(configuration));
        ValidateHostGraph(services => services.AddInventoryOutboxWorker(configuration));
        ValidateHostGraph(services => services.AddInventoryReadModelWorker(configuration));
    }

    /// <summary>
    /// Проверяет чистоту исходного кода <c>ProductsFlow.Inventory.Domain</c>:
    /// ноль скрытых вызовов <c>UtcNow</c> и ноль сокращённых параметров <c>CancellationToken ct</c>.
    /// </summary>
    [Fact]
    public void DomainSourceContainsZeroUtcNowAndZeroShortCt()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        string? domainDir = null;
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "backend", "services", "Inventory", "src", "Core", "ProductsFlow.Inventory.Domain");
            if (Directory.Exists(candidate))
            {
                domainDir = candidate;
                break;
            }

            current = current.Parent;
        }

        Assert.NotNull(domainDir);
        foreach (var file in Directory.EnumerateFiles(domainDir!, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var content = File.ReadAllText(file);
            Assert.DoesNotContain("DateTimeOffset.UtcNow", content, StringComparison.Ordinal);
            Assert.DoesNotContain("DateTime.UtcNow", content, StringComparison.Ordinal);
            Assert.DoesNotContain("CancellationToken ct", content, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Проверяет, что <c>Inventory.Host.Api</c> не использует <see cref="IHttpContextAccessor"/>
    /// и все REPR-эндпоинты <see cref="IEndpoint"/> объявлены как <c>sealed</c>.
    /// </summary>
    [Fact]
    public void HostApiEndpointsAreSealedAndAvoidHttpContextAccessor()
    {
        var endpoints = ApiAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IEndpoint).IsAssignableFrom(type))
            .ToArray();

        Assert.Equal(6, endpoints.Length);
        Assert.All(endpoints, endpoint =>
        {
            Assert.True(endpoint.IsSealed, $"{endpoint.Name} must be sealed.");
            var handleMethods = endpoint.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(method => string.Equals(method.Name, "Handle", StringComparison.Ordinal))
                .ToArray();
            Assert.Empty(handleMethods);
        });

        foreach (var type in ApiAssembly.GetTypes())
        {
            foreach (var ctor in type.GetConstructors())
            {
                Assert.DoesNotContain(ctor.GetParameters(), p => p.ParameterType == typeof(IHttpContextAccessor));
            }
        }
    }

    private static void ValidateHostGraph(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        configure(services);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    private static string[] GetReferencedAssemblyNames(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Select(name => name.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .ToArray();

    private static void AssertNoForbiddenReferences(
        string assemblyName,
        string[] referenced,
        string[] forbiddenPrefixes)
    {
        foreach (var prefix in forbiddenPrefixes)
        {
            var match = referenced.FirstOrDefault(r =>
                r.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            Assert.True(
                match is null,
                $"Assembly '{assemblyName}' must not reference '{match}' (forbidden prefix '{prefix}').");
        }
    }
}
