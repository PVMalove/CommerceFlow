using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Storefront.Application;
using ProductsFlow.Storefront.Application.Services;
using ProductsFlow.Storefront.Host.Api;
using ProductsFlow.Storefront.Host.Api.Auth;
using ProductsFlow.Storefront.Infrastructure;
using Xunit;

namespace ProductsFlow.Storefront.Tests;

/// <summary>
/// Архитектурные, DI (<c>ValidateOnBuild</c>) и операционные (Helm, Dockerfile, CI, k6, Keycloak Realm) тесты BFF.
/// </summary>
public sealed class BffOpsAndArchitectureTests
{
    /// <summary>Проверяет валидность полного DI-графа BFF с ValidateScopes и ValidateOnBuild.</summary>
    [Fact]
    public void BffApiHostValidatesOnBuild()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BffGrpc:CatalogAddress"] = "http://catalog-api:8081",
                ["BffGrpc:OrderAddress"] = "http://order-api:8081",
                ["BffGrpc:IdentityAddress"] = "http://identity-api:8081",
                ["BffKeycloak:Authority"] = "https://sso.example.test/realms/productsflow",
                ["BffKeycloak:WebRedirectUri"] = "https://shop.example.test/api/web/v1/auth/callback",
                ["BffRedis:ConnectionString"] = "localhost:6379,abortConnect=false",
                ["BffRedis:SessionEncryptionKey"] = "unit-test-key"
            })
            .Build();

        using var provider = new ServiceCollection()
            .AddLogging()
            .AddBffApi(configuration)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<BffCustomerFacade>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<BffChannelAuthenticator>());
    }

    /// <summary>Проверяет sealed-классы Options и отсутствие IHttpContextAccessor в BFF.</summary>
    [Fact]
    public void BffOptionsAreSealedAndHostAvoidsIHttpContextAccessor()
    {
        Assembly[] assemblies =
        [
            typeof(BffApplicationOptions).Assembly,
            typeof(BffGrpcClientOptions).Assembly,
            typeof(BffApiOptions).Assembly
        ];

        var nonSealedOptions = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false }
                           && type.Name.EndsWith("Options", StringComparison.Ordinal)
                           && !type.IsSealed)
            .Select(type => type.FullName)
            .ToArray();
        Assert.Empty(nonSealedOptions);

        var accessorTypes = typeof(BffApiOptions).Assembly.GetTypes()
            .Where(type => type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Any(ctor => ctor.GetParameters().Any(p => p.ParameterType == typeof(IHttpContextAccessor))))
            .ToArray();
        Assert.Empty(accessorTypes);
    }

    /// <summary>Проверяет наличие и ключевые директивы Dockerfile, Helm-чарта, Jenkinsfile, k6 и Keycloak Realm.</summary>
    [Fact]
    public void OpsArtifactsAndKeycloakRealmMatchBffSpec()
    {
        var backendRoot = FindBackendRoot();

        // Dockerfile
        var dockerfile = File.ReadAllText(Path.Combine(backendRoot, "services", "Storefront", "Dockerfile"));
        Assert.Contains("DOTNET_gcServer=1", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_GCDynamicAdaptationMode=1", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_GCHeapHardLimitPercent=0x4B", dockerfile, StringComparison.Ordinal);
        Assert.Contains("USER $APP_UID", dockerfile, StringComparison.Ordinal);

        // Helm chart
        var helmRoot = Path.Combine(backendRoot, "services", "Storefront", "helm", "storefront");
        var values = File.ReadAllText(Path.Combine(helmRoot, "values.yaml"));
        Assert.Contains("replicaCount: 3", values, StringComparison.Ordinal);
        Assert.Contains("topologySpreadConstraints:", values, StringComparison.Ordinal);
        Assert.Contains("ScheduleAnyway", values, StringComparison.Ordinal);

        var ingress = File.ReadAllText(Path.Combine(helmRoot, "templates", "ingress.yaml"));
        Assert.Contains("/api/web/v1", ingress, StringComparison.Ordinal);
        Assert.Contains("/api/ios/v1", ingress, StringComparison.Ordinal);

        var prometheusRule = File.ReadAllText(Path.Combine(helmRoot, "templates", "prometheusrule.yaml"));
        Assert.Contains("kind: PrometheusRule", prometheusRule, StringComparison.Ordinal);
        Assert.Contains("StorefrontApiCheckoutP99High", prometheusRule, StringComparison.Ordinal);

        // Jenkinsfile & k6
        var jenkinsfile = File.ReadAllText(Path.Combine(backendRoot, "services", "Storefront", "ci", "Jenkinsfile"));
        Assert.Contains("Helm Lint & Template Check", jenkinsfile, StringComparison.Ordinal);
        Assert.Contains("Load Test (k6 SLO gate)", jenkinsfile, StringComparison.Ordinal);

        var k6 = File.ReadAllText(Path.Combine(backendRoot, "loadtests", "k6", "storefront.js"));
        Assert.Contains("p(99)<200", k6, StringComparison.Ordinal);
        Assert.Contains("p(99)<700", k6, StringComparison.Ordinal);

        // Keycloak realm (bff-spec §9)
        var realmPath = Path.Combine(backendRoot, "services", "Identity", "keycloak", "productsflow-realm.json");
        using var realmDoc = JsonDocument.Parse(File.ReadAllText(realmPath));
        var clientIds = realmDoc.RootElement.GetProperty("clients")
            .EnumerateArray()
            .Select(client => client.GetProperty("clientId").GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("productsflow-web", clientIds);
        Assert.Contains("productsflow-ios", clientIds);
        Assert.Contains("productsflow-bff", clientIds);
        Assert.Contains("catalog-checkout", clientIds);
        Assert.Contains("order-api", clientIds);
    }

    private static string FindBackendRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "ProductsFlow.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate backend/ProductsFlow.sln.");
    }
}
