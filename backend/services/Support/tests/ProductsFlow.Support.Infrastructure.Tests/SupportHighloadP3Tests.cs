using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Support.Persistence.Postgres;

namespace ProductsFlow.Support.Infrastructure.Tests;

/// <summary>
/// Тесты Highload P3: Observability-as-Code (<c>PrometheusRule</c> во всех 5 Helm-чартах и Grafana RED/USE дашборд),
/// а также маршрутизация read-only запросов на PostgreSQL read-replica в Support, Identity и Order.
/// </summary>
public sealed class SupportHighloadP3Tests
{
    /// <summary>
    /// Проверяет наличие <c>PrometheusRule</c> (SLO-алерты и Circuit Breaker) во всех 5 Helm-чартах
    /// и корректность JSON-дашборда Grafana (<c>backend/observability/grafana/productsflow-highload-slo-dashboard.json</c>).
    /// </summary>
    [Fact]
    public void AllFiveServicesDefinePrometheusSloRulesAndValidGrafanaDashboard()
    {
        var backend = LocateBackendDirectory();
        string[] services = ["Catalog", "Identity", "Order", "Inventory", "Support"];

        foreach (var service in services)
        {
            var chartDir = Directory.GetDirectories(Path.Combine(backend, "services", service, "helm"))
                .Single(dir => Directory.Exists(Path.Combine(dir, "templates")));

            var rulePath = Path.Combine(chartDir, "templates", "prometheusrule.yaml");
            Assert.True(File.Exists(rulePath), $"{service}: missing templates/prometheusrule.yaml");

            var ruleYaml = File.ReadAllText(rulePath);
            Assert.Contains("apiVersion: monitoring.coreos.com/v1", ruleYaml, StringComparison.Ordinal);
            Assert.Contains("kind: PrometheusRule", ruleYaml, StringComparison.Ordinal);
            Assert.Contains(".Values.observability.prometheusRule.enabled", ruleYaml, StringComparison.Ordinal);
            Assert.Contains("0.005", ruleYaml, StringComparison.Ordinal);

            var valuesYaml = File.ReadAllText(Path.Combine(chartDir, "values.yaml"));
            Assert.Contains("prometheusRule:", valuesYaml, StringComparison.Ordinal);
        }

        var dashboardPath = Path.Combine(backend, "observability", "grafana", "productsflow-highload-slo-dashboard.json");
        Assert.True(File.Exists(dashboardPath), "Missing unified Grafana RED/USE dashboard JSON.");

        using var document = JsonDocument.Parse(File.ReadAllText(dashboardPath));
        Assert.Equal("productsflow-highload-slo", document.RootElement.GetProperty("uid").GetString());
        var panels = document.RootElement.GetProperty("panels");
        Assert.True(panels.GetArrayLength() >= 7);
    }

    /// <summary>
    /// Проверяет поддержку read-replica в <see cref="SupportPostgresOptions"/>, <see cref="ISupportPostgresConnectionFactory"/>
    /// и проброс опциональной переменной <c>*Postgres__ReadOnlyConnectionString</c> в Helm-деплойментах API
    /// для Identity, Order и Support.
    /// </summary>
    [Fact]
    public void ReadReplicaOptionsConnectionFactoryAndHelmApiDeploymentsAreConfigured()
    {
        var options = new SupportPostgresOptions
        {
            ConnectionString = "Host=pg-primary;Database=support;Username=app",
            ReadOnlyConnectionString = "Host=pg-replica;Database=support;Username=app"
        };
        Assert.True(options.HasDedicatedReadReplica);
        var effectiveReplica = options.BuildEffectiveReadOnlyConnectionString();
        Assert.Contains("Host=pg-replica", effectiveReplica, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Search Path=support,public", effectiveReplica, StringComparison.OrdinalIgnoreCase);

        var configWithReplica = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SupportPostgres:ConnectionString"] = "Host=pg-primary;Database=support;Username=app",
                ["SupportPostgres:ReadOnlyConnectionString"] = "Host=pg-replica;Database=support;Username=app"
            })
            .Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSupportPostgresPersistence(configWithReplica);
        using var provider = services.BuildServiceProvider();
        Assert.True(provider.GetRequiredService<ISupportPostgresConnectionFactory>().UsesDedicatedReadReplica);

        var backend = LocateBackendDirectory();
        (string Service, string Chart, string EnvVar)[] replicaCharts =
        [
            ("Identity", "identity", "IdentityPostgres__ReadOnlyConnectionString"),
            ("Order", "order", "OrderPostgres__ReadOnlyConnectionString"),
            ("Support", "support", "SupportPostgres__ReadOnlyConnectionString")
        ];

        foreach (var (service, chart, envVar) in replicaCharts)
        {
            var deploymentPath = Path.Combine(backend, "services", service, "helm", chart, "templates", "deployment-api.yaml");
            var deploymentYaml = File.ReadAllText(deploymentPath);
            Assert.Contains(envVar, deploymentYaml, StringComparison.Ordinal);
            Assert.Contains("dbReadOnlyConnectionStringKey", deploymentYaml, StringComparison.Ordinal);
        }
    }

    private static string LocateBackendDirectory()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "backend", "observability");
            if (Directory.Exists(candidate))
            {
                return Path.Combine(current.FullName, "backend");
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate backend directory.");
    }
}
