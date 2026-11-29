using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Host.Api;
using ProductsFlow.Support.Host.Api.Endpoints;
using ProductsFlow.Support.Host.Migrator;
using ProductsFlow.Support.Host.TelegramWorker;
using ProductsFlow.Support.Host.TicketWorker;
using ProductsFlow.Support.Host.VoiceWorker;

namespace ProductsFlow.Support.Infrastructure.Tests;

/// <summary>
/// Архитектурные стражи (Architecture Guardrails) микросервиса <c>Support</c> (запускаются без Docker):
/// проверяют чистоту <c>Core</c>, Bulkhead-изоляцию 5 хостов (<c>Api</c>, <c>Migrator</c>,
/// <c>TicketWorker</c>, <c>VoiceWorker</c>, <c>TelegramWorker</c>), совместимость 4 не-веб хостов
/// с <c>dotnet/runtime:10.0</c> (<c>Observability.Core</c>) и <c>ValidateOnBuild = true</c>.
/// </summary>
public sealed class SupportArchitectureTests
{
    private static readonly Assembly DomainAssembly = typeof(Ticket).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(global::ProductsFlow.Support.Application.Inject).Assembly;
    private static readonly Assembly ApiAssembly = typeof(global::ProductsFlow.Support.Host.Api.Inject).Assembly;
    private static readonly Assembly MigratorAssembly = typeof(global::ProductsFlow.Support.Host.Migrator.Inject).Assembly;
    private static readonly Assembly TicketWorkerAssembly = typeof(global::ProductsFlow.Support.Host.TicketWorker.Inject).Assembly;
    private static readonly Assembly VoiceWorkerAssembly = typeof(global::ProductsFlow.Support.Host.VoiceWorker.Inject).Assembly;
    private static readonly Assembly TelegramWorkerAssembly = typeof(global::ProductsFlow.Support.Host.TelegramWorker.Inject).Assembly;

    /// <summary>
    /// Проверяет, что <c>ProductsFlow.Support.Domain</c> ссылается только на <c>Kernel.Domain</c>
    /// и не зависит от EF Core, Npgsql, Redis, S3, MassTransit, RabbitMQ, ASP.NET Core и DI.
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
            "StackExchange.Redis",
            "AWSSDK",
            "MassTransit",
            "RabbitMQ",
            "System.Text.Json",
            "OpenTelemetry",
            "ProductsFlow.Support.Application",
            "ProductsFlow.Support.Infrastructure",
            "ProductsFlow.Support.Persistence",
            "ProductsFlow.Support.Storage",
            "ProductsFlow.Support.Realtime",
            "ProductsFlow.Support.Telegram",
            "ProductsFlow.Support.IdentityClient",
            "ProductsFlow.Support.Host",
            "ProductsFlow.Observability"
        ];

        AssertNoForbiddenReferences("ProductsFlow.Support.Domain", referenced, forbiddenPrefixes);
    }

    /// <summary>
    /// Проверяет, что <c>ProductsFlow.Support.Application</c> не зависит от инфраструктурных адаптеров и хостов.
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
            "StackExchange.Redis",
            "AWSSDK",
            "MassTransit",
            "RabbitMQ",
            "OpenTelemetry",
            "ProductsFlow.Support.Infrastructure",
            "ProductsFlow.Support.Persistence",
            "ProductsFlow.Support.Storage",
            "ProductsFlow.Support.Realtime",
            "ProductsFlow.Support.Telegram",
            "ProductsFlow.Support.IdentityClient",
            "ProductsFlow.Support.Host",
            "ProductsFlow.Observability"
        ];

        AssertNoForbiddenReferences("ProductsFlow.Support.Application", referenced, forbiddenPrefixes);
    }

    /// <summary>
    /// Проверяет, что 4 не-веб хоста используют чистый <c>ProductsFlow.Observability.Core</c>
    /// без <c>Microsoft.AspNetCore</c> (совместимость с минимальным <c>dotnet/runtime:10.0</c>).
    /// </summary>
    [Fact]
    public void NonWebHostsUseObservabilityCoreWithoutAspNetCoreDependency()
    {
        foreach (var assembly in new[] { MigratorAssembly, TicketWorkerAssembly, VoiceWorkerAssembly, TelegramWorkerAssembly })
        {
            var referenced = GetReferencedAssemblyNames(assembly);
            Assert.Contains("ProductsFlow.Observability.Core", referenced);
            Assert.DoesNotContain("ProductsFlow.Observability", referenced);
            AssertNoForbiddenReferences(assembly.GetName().Name!, referenced, ["Microsoft.AspNetCore"]);
        }
    }

    /// <summary>
    /// Проверяет Bulkhead-изоляцию 5 хостов Support:
    /// <c>Api</c> не знает про Telegram; <c>Migrator</c> не знает про Telegram/Redis/Identity;
    /// <c>TicketWorker</c> изолирован от Telegram/Audio/Identity;
    /// <c>VoiceWorker</c> изолирован от Telegram/Identity;
    /// <c>TelegramWorker</c> изолирован от Audio/Redis/Identity.
    /// </summary>
    [Fact]
    public void HostsEnforceBulkheadIsolationAcrossAdapters()
    {
        AssertNoForbiddenReferences(
            "ProductsFlow.Support.Host.Api",
            GetReferencedAssemblyNames(ApiAssembly),
            ["ProductsFlow.Support.Telegram", "FluentValidation"]);

        AssertNoForbiddenReferences(
            "ProductsFlow.Support.Host.Migrator",
            GetReferencedAssemblyNames(MigratorAssembly),
            ["ProductsFlow.Support.Telegram", "ProductsFlow.Support.Realtime", "ProductsFlow.Support.IdentityClient"]);

        AssertNoForbiddenReferences(
            "ProductsFlow.Support.Host.TicketWorker",
            GetReferencedAssemblyNames(TicketWorkerAssembly),
            ["ProductsFlow.Support.Telegram", "ProductsFlow.Support.Storage", "ProductsFlow.Support.IdentityClient"]);

        AssertNoForbiddenReferences(
            "ProductsFlow.Support.Host.VoiceWorker",
            GetReferencedAssemblyNames(VoiceWorkerAssembly),
            ["ProductsFlow.Support.Telegram", "ProductsFlow.Support.IdentityClient"]);

        AssertNoForbiddenReferences(
            "ProductsFlow.Support.Host.TelegramWorker",
            GetReferencedAssemblyNames(TelegramWorkerAssembly),
            ["ProductsFlow.Support.Storage", "ProductsFlow.Support.Realtime", "ProductsFlow.Support.IdentityClient"]);
    }

    /// <summary>
    /// Проверяет целостность DI-графов всех 5 хостов Support через <c>ValidateOnBuild = true</c> и <c>ValidateScopes = true</c>.
    /// </summary>
    [Fact]
    public void AllFiveHostsPassServiceProviderValidateOnBuildAndValidateScopes()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SupportPostgres:ConnectionString"] = "Host=localhost;Database=productsflow_support;Username=postgres",
                ["SupportAudio:Endpoint"] = "http://localhost:9000",
                ["SupportAudio:BucketName"] = "support-audio",
                ["SupportRedis:ConnectionString"] = "localhost:6379",
                ["SupportTelegram:ApiBaseAddress"] = "https://api.telegram.org",
                ["SupportIdentity:BaseAddress"] = "https://identity.productsflow.local",
                ["Observability:OtlpEndpoint"] = string.Empty,
                ["Observability:PrometheusEnabled"] = "false"
            })
            .Build();

        ValidateHostGraph(services => services.AddSupportHostApi(configuration));
        ValidateHostGraph(services => services.AddSupportMigrator(configuration));
        ValidateHostGraph(services => services.AddSupportTicketWorker(configuration), provider =>
        {
            Assert.IsType<SupportPostgresOutboxTransactionFactory>(provider.GetRequiredService<ProductsFlow.Kernel.Platform.Outbox.IOutboxTransactionFactory>());
            Assert.IsType<SupportRabbitMqOutboxTransport>(provider.GetRequiredService<ProductsFlow.Kernel.Platform.Outbox.IOutboxTransport>());
            Assert.NotNull(provider.GetRequiredService<SupportReadyIntakeProcessorService>());
        });
        ValidateHostGraph(services => services.AddSupportVoiceWorker(configuration), provider =>
        {
            using var scope = provider.CreateScope();
            Assert.IsType<PostgresSupportVoiceJobProcessor>(scope.ServiceProvider.GetRequiredService<ISupportVoiceJobProcessor>());
        });
        ValidateHostGraph(services => services.AddSupportTelegramWorker(configuration), provider =>
        {
            using var scope = provider.CreateScope();
            Assert.IsType<PostgresSupportTelegramUpdateHandler>(scope.ServiceProvider.GetRequiredService<ISupportTelegramUpdateHandler>());
            Assert.IsType<PostgresSupportTelegramNotificationDispatcher>(scope.ServiceProvider.GetRequiredService<ISupportTelegramNotificationDispatcher>());
        });
    }

    /// <summary>
    /// Проверяет разбор флагов CLI PreSync-мигратора и отклонение неизвестных или пустых аргументов.
    /// </summary>
    [Fact]
    public void MigratorCommandParsesValidFlagsAndRejectsInvalidInput()
    {
        var command = SupportMigratorCommand.Parse(["--migrate", "--prepare-audio"]);
        Assert.True(command.RunPostgresMigrations);
        Assert.True(command.PrepareAudioBucket);
        Assert.False(command.ImportPythonHistory);

        Assert.Throws<ArgumentException>(() => SupportMigratorCommand.Parse([]));
        Assert.Throws<ArgumentException>(() => SupportMigratorCommand.Parse(["--unknown"]));
    }

    /// <summary>
    /// Проверяет чистоту исходного кода <c>ProductsFlow.Support.Domain</c>:
    /// ноль скрытых вызовов <c>UtcNow</c> и ноль сокращённых параметров <c>CancellationToken ct</c>.
    /// </summary>
    [Fact]
    public void DomainSourceContainsZeroUtcNowAndZeroShortCt()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        string? domainDir = null;
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "backend", "services", "Support", "src", "Core", "ProductsFlow.Support.Domain");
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
    /// Проверяет, что <c>ProductsFlow.Support.Host.Api</c> не использует <see cref="IHttpContextAccessor"/>,
    /// все 16 REPR-эндпоинтов <see cref="IEndpoint"/> объявлены как <c>sealed</c>, не содержат метод <c>Handle</c>
    /// и автоматически регистрируются через <c>Scrutor</c>.
    /// </summary>
    [Fact]
    public void HostApiEndpointsAreSealedAvoidHttpContextAccessorAndRegisterViaScrutor()
    {
        var endpoints = ApiAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IEndpoint).IsAssignableFrom(type))
            .ToArray();

        Assert.Equal(17, endpoints.Length);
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

        var services = new ServiceCollection();
        services.AddSupportApiTransport();
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
        Assert.Equal(17, provider.GetServices<IEndpoint>().Count());
    }

    private static void ValidateHostGraph(Action<IServiceCollection> configure, Action<ServiceProvider>? assert = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        configure(services);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
        assert?.Invoke(provider);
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
