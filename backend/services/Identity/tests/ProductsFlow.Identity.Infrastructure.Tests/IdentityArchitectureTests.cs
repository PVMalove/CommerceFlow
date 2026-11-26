using System.Reflection;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Identity.Host.Api;
using ProductsFlow.Identity.Host.Api.Endpoints;
using ProductsFlow.Identity.Host.KeycloakWorker;
using ProductsFlow.Identity.Host.Migrator;
using ProductsFlow.Identity.Host.OutboxWorker;

namespace ProductsFlow.Identity.Infrastructure.Tests;

/// <summary>
/// Архитектурные стражи (Architecture Guardrails) микросервиса <c>Identity</c> (запускаются без Docker):
/// проверяют чистоту <c>Core</c>, изоляцию 4 хостов (<c>Api</c>, <c>Migrator</c>, <c>OutboxWorker</c>, <c>KeycloakWorker</c>),
/// разделение секретов/адаптеров (RabbitMQ vs Keycloak), совместимость 3 не-веб хостов с <c>dotnet/runtime:10.0</c>
/// (<c>Observability.Core</c>) и целостность DI-графов (<c>ValidateOnBuild = true</c>, <c>ValidateScopes = true</c>).
/// </summary>
public sealed class IdentityArchitectureTests
{
    private static readonly Assembly DomainAssembly = typeof(global::ProductsFlow.Identity.Domain.Aggregates.User).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(global::ProductsFlow.Identity.Application.Inject).Assembly;
    private static readonly Assembly PostgresAssembly = typeof(global::ProductsFlow.Identity.Persistence.Postgres.Inject).Assembly;
    private static readonly Assembly KeycloakAssembly = typeof(global::ProductsFlow.Identity.Keycloak.Inject).Assembly;
    private static readonly Assembly InfrastructureAssembly = typeof(global::ProductsFlow.Identity.Infrastructure.Inject).Assembly;
    private static readonly Assembly ApiAssembly = typeof(global::ProductsFlow.Identity.Host.Api.Inject).Assembly;
    private static readonly Assembly MigratorAssembly = typeof(global::ProductsFlow.Identity.Host.Migrator.Inject).Assembly;
    private static readonly Assembly OutboxWorkerAssembly = typeof(global::ProductsFlow.Identity.Host.OutboxWorker.Inject).Assembly;
    private static readonly Assembly KeycloakWorkerAssembly = typeof(global::ProductsFlow.Identity.Host.KeycloakWorker.Inject).Assembly;

    /// <summary>Проверяет, что <c>ProductsFlow.Identity.Domain</c> ссылается только на <c>Kernel.Domain</c>.</summary>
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
            "RabbitMQ",
            "Confluent.Kafka",
            "ProductsFlow.Messaging",
            "System.Text.Json",
            "OpenTelemetry",
            "ProductsFlow.Identity.Application",
            "ProductsFlow.Identity.Infrastructure",
            "ProductsFlow.Identity.Persistence",
            "ProductsFlow.Identity.Keycloak",
            "ProductsFlow.Identity.Host",
            "ProductsFlow.Observability"
        ];

        AssertNoForbiddenReferences("ProductsFlow.Identity.Domain", referenced, forbiddenPrefixes);
    }

    /// <summary>Проверяет, что <c>ProductsFlow.Identity.Application</c> не зависит от инфраструктуры, транспорта и хостов.</summary>
    [Fact]
    public void ApplicationAssemblyHasZeroInfrastructureOrTransportDependencies()
    {
        var referenced = GetReferencedAssemblyNames(ApplicationAssembly);
        string[] forbiddenPrefixes =
        [
            "Microsoft.EntityFrameworkCore",
            "Microsoft.AspNetCore",
            "Npgsql",
            "RabbitMQ",
            "Confluent.Kafka",
            "ProductsFlow.Messaging",
            "System.Text.Json",
            "OpenTelemetry",
            "ProductsFlow.Identity.Infrastructure",
            "ProductsFlow.Identity.Persistence",
            "ProductsFlow.Identity.Keycloak",
            "ProductsFlow.Identity.Host",
            "ProductsFlow.Observability"
        ];

        AssertNoForbiddenReferences("ProductsFlow.Identity.Application", referenced, forbiddenPrefixes);
    }

    /// <summary>Проверяет, что 3 не-веб хоста используют <c>Observability.Core</c> без <c>Microsoft.AspNetCore</c>.</summary>
    [Fact]
    public void NonWebHostsUseObservabilityCoreWithoutAspNetCoreDependency()
    {
        foreach (var assembly in new[] { MigratorAssembly, OutboxWorkerAssembly, KeycloakWorkerAssembly })
        {
            var referenced = GetReferencedAssemblyNames(assembly);
            Assert.Contains("ProductsFlow.Observability.Core", referenced);
            Assert.DoesNotContain("ProductsFlow.Observability", referenced);
            AssertNoForbiddenReferences(assembly.GetName().Name!, referenced, ["Microsoft.AspNetCore"]);
        }
    }

    /// <summary>
    /// Проверяет жёсткий Bulkhead Pattern и изоляцию адаптеров между хостами:
    /// API не ссылается на Keycloak Admin и RabbitMQ; OutboxWorker не ссылается на Keycloak Admin;
    /// KeycloakWorker не ссылается на RabbitMQ; Migrator не ссылается на RabbitMQ, Keycloak и EF Core.
    /// </summary>
    [Fact]
    public void HostsEnforceBulkheadAndAdapterIsolation()
    {
        AssertNoForbiddenReferences("ProductsFlow.Identity.Host.Api", GetReferencedAssemblyNames(ApiAssembly),
            ["RabbitMQ", "ProductsFlow.Messaging", "ProductsFlow.Identity.Keycloak", "FluentValidation"]);

        AssertNoForbiddenReferences("ProductsFlow.Identity.Host.OutboxWorker", GetReferencedAssemblyNames(OutboxWorkerAssembly),
            ["ProductsFlow.Identity.Keycloak"]);

        AssertNoForbiddenReferences("ProductsFlow.Identity.Host.KeycloakWorker", GetReferencedAssemblyNames(KeycloakWorkerAssembly),
            ["RabbitMQ", "ProductsFlow.Messaging"]);

        AssertNoForbiddenReferences("ProductsFlow.Identity.Host.Migrator", GetReferencedAssemblyNames(MigratorAssembly),
            ["RabbitMQ", "ProductsFlow.Messaging", "ProductsFlow.Identity.Keycloak", "Microsoft.EntityFrameworkCore"]);

        AssertNoForbiddenReferences("ProductsFlow.Identity.Keycloak", GetReferencedAssemblyNames(KeycloakAssembly),
            ["Npgsql", "Microsoft.EntityFrameworkCore", "RabbitMQ", "Microsoft.AspNetCore"]);

        _ = PostgresAssembly;
        _ = InfrastructureAssembly;
    }

    /// <summary>Проверяет целостность DI-графов всех 4 хостов Identity через <c>ValidateOnBuild</c> и <c>ValidateScopes</c>.</summary>
    [Fact]
    public void AllFourHostsPassServiceProviderValidateOnBuildAndValidateScopes()
    {
        var proofKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["IdentityPostgres:ConnectionString"] = "Host=localhost;Database=productsflow_identity;Username=postgres",
                ["Keycloak:Authority"] = "https://sso.example.test/realms/productsflow",
                ["Keycloak:RevocationClientId"] = "identity-revocation",
                ["Keycloak:RevocationClientSecret"] = "test-secret",
                ["RabbitMq:Address"] = "amqp://localhost:5672/",
                ["RabbitMq:Username"] = "guest",
                ["RabbitMq:Password"] = "guest",
                ["RabbitMq:DeactivationProofKey"] = proofKey,
                ["Observability:OtlpEndpoint"] = string.Empty,
                ["Observability:PrometheusEnabled"] = "false"
            })
            .Build();

        ValidateHostGraph(services => services.AddIdentityApi(configuration));
        ValidateHostGraph(services => services.AddIdentityMigrator(configuration));
        ValidateHostGraph(services => services.AddIdentityOutboxWorker(configuration));
        ValidateHostGraph(services => services.AddIdentityKeycloakWorker(configuration));
    }

    /// <summary>Проверяет чистоту исходного кода <c>ProductsFlow.Identity.Domain</c>: 0 <c>UtcNow</c> и 0 сокращений <c>CancellationToken ct</c>.</summary>
    [Fact]
    public void DomainSourceContainsZeroUtcNowAndZeroShortCt()
    {
        var domainDir = FindBackendRelativePath("services", "Identity", "src", "Core", "ProductsFlow.Identity.Domain");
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

    /// <summary>Проверяет, что все 12 REPR-эндпоинтов <c>Host.Api</c> объявлены как <c>sealed</c>, не используют <see cref="IHttpContextAccessor"/> и не объявляют метод <c>Handle</c>.</summary>
    [Fact]
    public void HostApiEndpointsAreSealedAvoidHttpContextAccessorAndDoNotDeclareHandle()
    {
        var endpoints = ApiAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IEndpoint).IsAssignableFrom(type))
            .ToArray();

        Assert.Equal(12, endpoints.Length);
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

    /// <summary>Проверяет правило <c>1 публичный тип = 1 файл</c> с точным совпадением имени во всём исходном коде Identity.</summary>
    [Fact]
    public void AllIdentitySourceFilesFollowOnePublicTypePerFileRule()
    {
        var srcDir = FindBackendRelativePath("services", "Identity", "src");
        Assert.NotNull(srcDir);

        var regex = new System.Text.RegularExpressions.Regex(
            @"^\s*public\s+(?:sealed\s+|static\s+|abstract\s+|readonly\s+|partial\s+)*(?:class|record|interface|enum|struct)\s+(?:record\s+struct\s+|struct\s+)?([A-Za-z0-9_]+)",
            System.Text.RegularExpressions.RegexOptions.Multiline);

        foreach (var file in Directory.EnumerateFiles(srcDir!, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var matches = regex.Matches(File.ReadAllText(file))
                .Select(match => match.Groups[1].Value)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            Assert.True(matches.Length <= 1,
                $"File '{file}' declares multiple public types: {string.Join(", ", matches)}.");
            if (matches.Length == 1)
            {
                Assert.Equal($"{matches[0]}.cs", Path.GetFileName(file));
            }
        }
    }

    internal static string? FindBackendRelativePath(params string[] segments)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var direct = Path.Combine([current.FullName, .. segments]);
            if (Directory.Exists(direct) || File.Exists(direct))
            {
                return direct;
            }

            var viaBackend = Path.Combine([current.FullName, "backend", .. segments]);
            if (Directory.Exists(viaBackend) || File.Exists(viaBackend))
            {
                return viaBackend;
            }

            current = current.Parent;
        }

        return null;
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
