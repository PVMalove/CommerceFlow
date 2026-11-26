using System.Reflection;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using ProductsFlow.Catalog.Api.Endpoints;
using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.Contracts.Events;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.DomainEvents;
using ProductsFlow.Catalog.Host.Migrator;
using ProductsFlow.Catalog.Host.ReadModelWorker;
using ProductsFlow.Catalog.Host.SearchWorker;
using ProductsFlow.Catalog.IdentityClient;
using ProductsFlow.Catalog.Persistence.SqlServer;
using ProductsFlow.Catalog.ReadModel.Postgres;
using ProductsFlow.Catalog.Search;
using ProductsFlow.Catalog.Storage;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Автоматические архитектурные тесты (Architecture Guardrails), запускаемые на каждом <c>dotnet test</c> без Docker.
/// Защищают границы Clean Architecture, изоляцию 6 хостов, Vertical Slice REPR, отсутствие <c>IHttpContextAccessor</c>
/// и требования <c>sealed</c> для JIT-девиртуализации при тиражировании эталона Catalog на остальные 5 микросервисов.
/// </summary>
public sealed class CatalogArchitectureTests
{
    private static readonly Assembly DomainAssembly = typeof(Product).Assembly;
    private static readonly Assembly ContractsAssembly = typeof(ProductCreatedV2).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(Catalog.Application.Inject).Assembly;
    private static readonly Assembly ApiAssembly = typeof(IEndpoint).Assembly;
    private static readonly Assembly ReadModelWorkerAssembly = typeof(CatalogReadModelWorker).Assembly;
    private static readonly Assembly SearchWorkerAssembly = typeof(CatalogSearchWorker).Assembly;
    private static readonly Assembly MigratorAssembly = typeof(Catalog.Host.Migrator.Inject).Assembly;
    private static readonly Assembly SqlServerAssembly = typeof(Catalog.Persistence.SqlServer.Inject).Assembly;
    private static readonly Assembly ReadModelPostgresAssembly = typeof(Catalog.ReadModel.Postgres.Inject).Assembly;
    private static readonly Assembly SearchAssembly = typeof(Catalog.Search.Inject).Assembly;
    private static readonly Assembly StorageAssembly = typeof(Catalog.Storage.Inject).Assembly;
    private static readonly Assembly IdentityClientAssembly = typeof(Catalog.IdentityClient.Inject).Assembly;

    /// <summary>
    /// Проверяет чистоту <c>Catalog.Domain</c>: 0 ссылок на EF Core, СУБД, ASP.NET Core, RabbitMQ, OpenTelemetry, FluentValidation и адаптеры.
    /// </summary>
    [Fact]
    public void DomainAssemblyHasZeroInfrastructureOrFrameworkDependencies()
    {
        var referenced = GetReferencedAssemblyNames(DomainAssembly);
        string[] forbiddenPrefixes =
        [
            "Microsoft.EntityFrameworkCore",
            "Microsoft.AspNetCore",
            "Microsoft.Data.SqlClient",
            "Npgsql",
            "Dapper",
            "RabbitMQ",
            "OpenSearch",
            "StackExchange.Redis",
            "AWSSDK",
            "FluentValidation",
            "OpenTelemetry",
            "ProductsFlow.Catalog.Application",
            "ProductsFlow.Catalog.Contracts",
            "ProductsFlow.Catalog.Persistence",
            "ProductsFlow.Catalog.ReadModel",
            "ProductsFlow.Catalog.Search",
            "ProductsFlow.Catalog.Storage",
            "ProductsFlow.Catalog.IdentityClient",
            "ProductsFlow.Catalog.Infrastructure",
            "ProductsFlow.Catalog.Host",
            "ProductsFlow.Observability"
        ];

        AssertNoForbiddenReferences("ProductsFlow.Catalog.Domain", referenced, forbiddenPrefixes);
    }

    /// <summary>
    /// Проверяет, что <c>Catalog.Contracts</c> не ссылается на <c>Catalog.Domain</c>, <c>Catalog.Application</c> и инфраструктуру.
    /// </summary>
    [Fact]
    public void ContractsAssemblyIsDecoupledFromDomainApplicationAndInfrastructure()
    {
        var referenced = GetReferencedAssemblyNames(ContractsAssembly);
        string[] forbiddenPrefixes =
        [
            "ProductsFlow.Catalog.Domain",
            "ProductsFlow.Catalog.Application",
            "ProductsFlow.Catalog.Persistence",
            "ProductsFlow.Catalog.ReadModel",
            "ProductsFlow.Catalog.Search",
            "ProductsFlow.Catalog.Storage",
            "ProductsFlow.Catalog.IdentityClient",
            "ProductsFlow.Catalog.Infrastructure",
            "Microsoft.EntityFrameworkCore",
            "Npgsql",
            "Microsoft.Data.SqlClient"
        ];

        AssertNoForbiddenReferences("ProductsFlow.Catalog.Contracts", referenced, forbiddenPrefixes);
    }

    /// <summary>
    /// Проверяет, что <c>Catalog.Application</c> не зависит от инфраструктурных адаптеров, ASP.NET Core и OpenTelemetry SDK.
    /// </summary>
    [Fact]
    public void ApplicationAssemblyHasZeroInfrastructureTransportOrOtelSdkDependencies()
    {
        var referenced = GetReferencedAssemblyNames(ApplicationAssembly);
        string[] forbiddenPrefixes =
        [
            "Microsoft.EntityFrameworkCore",
            "Microsoft.AspNetCore",
            "Microsoft.Data.SqlClient",
            "Npgsql",
            "Dapper",
            "RabbitMQ",
            "OpenSearch",
            "StackExchange.Redis",
            "AWSSDK",
            "OpenTelemetry",
            "ProductsFlow.Catalog.Persistence",
            "ProductsFlow.Catalog.ReadModel",
            "ProductsFlow.Catalog.Search",
            "ProductsFlow.Catalog.Storage",
            "ProductsFlow.Catalog.IdentityClient",
            "ProductsFlow.Catalog.Infrastructure",
            "ProductsFlow.Catalog.Host",
            "ProductsFlow.Observability"
        ];

        AssertNoForbiddenReferences("ProductsFlow.Catalog.Application", referenced, forbiddenPrefixes);
    }

    /// <summary>
    /// Проверяет жёсткую изоляцию 6-го хоста <c>Host.ReadModelWorker</c> (Bulkhead Pattern):
    /// никаких ссылок на MS SQL Server, OpenSearch, Redis, MinIO, IdentityClient и ASP.NET Core.
    /// </summary>
    [Fact]
    public void ReadModelWorkerIsStrictlyIsolatedFromWriteDbSearchStorageIdentityAndAspNetCore()
    {
        var referenced = GetReferencedAssemblyNames(ReadModelWorkerAssembly);
        string[] forbiddenPrefixes =
        [
            "ProductsFlow.Catalog.Persistence.SqlServer",
            "ProductsFlow.Catalog.Search",
            "ProductsFlow.Catalog.Storage",
            "ProductsFlow.Catalog.IdentityClient",
            "ProductsFlow.Catalog.Infrastructure",
            "Microsoft.AspNetCore",
            "ProductsFlow.Observability.Middleware"
        ];

        AssertNoForbiddenReferences("ProductsFlow.Catalog.Host.ReadModelWorker", referenced, forbiddenPrefixes);
        Assert.DoesNotContain("ProductsFlow.Observability", referenced);
    }

    /// <summary>
    /// Проверяет, что worker-хосты (<c>SearchWorker</c>, <c>ReadModelWorker</c>, <c>Migrator</c>) не тащат
    /// веб-зависимость <c>ProductsFlow.Observability</c> (совместимость с минимальным образом <c>dotnet/runtime:10.0</c>).
    /// </summary>
    [Fact]
    public void NonWebHostsUseObservabilityCoreWithoutAspNetCoreFrameworkDependency()
    {
        foreach (var assembly in new[] { ReadModelWorkerAssembly, SearchWorkerAssembly, MigratorAssembly })
        {
            var referenced = GetReferencedAssemblyNames(assembly);
            Assert.Contains("ProductsFlow.Observability.Core", referenced);
            Assert.DoesNotContain("ProductsFlow.Observability", referenced);
            AssertNoForbiddenReferences(assembly.GetName().Name!, referenced, ["Microsoft.AspNetCore"]);
        }
    }

    /// <summary>
    /// Проверяет, что все конкретные <c>IEndpoint</c>, <c>AbstractValidator&lt;T&gt;</c>, <c>ICommandHandler</c>,
    /// <c>IQueryHandler</c> и доменные события <see cref="ProductDomainEvent"/> объявлены как <c>sealed</c> для JIT-девиртуализации.
    /// </summary>
    [Fact]
    public void EndpointsValidatorsHandlersAndDomainEventsAreSealed()
    {
        var nonSealedEndpoints = ApiAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IEndpoint).IsAssignableFrom(type) &&
                           !type.IsSealed)
            .Select(type => type.FullName)
            .ToArray();
        Assert.Empty(nonSealedEndpoints);

        AssertNoForbiddenReferences("ProductsFlow.Catalog.Host.Api", GetReferencedAssemblyNames(ApiAssembly),
            ["FluentValidation"]);

        var endpointsWithHandle = ApiAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IEndpoint).IsAssignableFrom(type))
            .Where(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Any(method => string.Equals(method.Name, "Handle", StringComparison.Ordinal)))
            .Select(type => type.FullName)
            .ToArray();
        Assert.Empty(endpointsWithHandle);

        var apiValidators = ApiAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } &&
                           ImplementsGenericInterface(type, typeof(IValidator<>)))
            .Select(type => type.FullName)
            .ToArray();
        Assert.Empty(apiValidators);

        var nonSealedValidators = ApplicationAssembly.GetTypes()
            .Where(type =>
                type is { IsClass: true, IsAbstract: false } &&
                ImplementsGenericInterface(type, typeof(IValidator<>)) && !type.IsSealed)
            .Select(type => type.FullName)
            .ToArray();
        Assert.Empty(nonSealedValidators);

        var nonSealedHandlers = ApplicationAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false }
                           && (ImplementsGenericInterface(type, typeof(ICommandHandler<>))
                               || ImplementsGenericInterface(type, typeof(ICommandHandler<,>))
                               || ImplementsGenericInterface(type, typeof(IQueryHandler<,>)))
                           && !type.IsSealed)
            .Select(type => type.FullName)
            .ToArray();
        Assert.Empty(nonSealedHandlers);

        var nonSealedEvents = DomainAssembly.GetTypes()
            .Where(type =>
                type is { IsClass: true, IsAbstract: false } && typeof(ProductDomainEvent).IsAssignableFrom(type) &&
                !type.IsSealed)
            .Select(type => type.FullName)
            .ToArray();
        Assert.Empty(nonSealedEvents);
    }

    /// <summary>
    /// Проверяет отсутствие <see cref="IHttpContextAccessor"/> (<c>AsyncLocal&lt;T&gt;</c>) во всех типах <c>Host.Api</c>:
    /// используется O(1) <c>HttpContext.Features</c> + <c>BindAsync</c>.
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
    /// Проверяет, что ни один адаптер инфраструктуры не зависит от хостов (<c>Host.*</c>) или друг от друга
    /// (кроме разрешённых контрактов <c>Core</c>).
    /// </summary>
    [Fact]
    public void InfrastructureAdaptersRemainIndependentFromHostsAndSiblingAdapters()
    {
        var adapters = new[]
        {
            SqlServerAssembly,
            ReadModelPostgresAssembly,
            SearchAssembly,
            StorageAssembly,
            IdentityClientAssembly
        };

        foreach (var adapter in adapters)
        {
            var name = adapter.GetName().Name!;
            var referenced = GetReferencedAssemblyNames(adapter);
            var forbidden = adapters
                .Select(other => other.GetName().Name!)
                .Where(otherName => !string.Equals(otherName, name, StringComparison.Ordinal))
                .Append("ProductsFlow.Catalog.Host")
                .Append("ProductsFlow.Catalog.Infrastructure")
                .ToArray();

            AssertNoForbiddenReferences(name, referenced, forbidden);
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

    private static bool ImplementsGenericInterface(Type type, Type genericInterfaceDefinition) =>
        type.GetInterfaces().Any(iface =>
            iface.IsGenericType && iface.GetGenericTypeDefinition() == genericInterfaceDefinition);
}
