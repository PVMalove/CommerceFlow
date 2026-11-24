using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Infrastructure.Repositories;
using ProductsFlow.Catalog.Worker;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.TestSupport.Containers;
using RabbitMQ.Client;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверяет путь RabbitMQ → inbox/проекция → HTTP, повторы, DLQ и восстановление worker после сбоя брокера.
/// </summary>
public class CatalogProjectionWorkerIntegrationTests
{
    /// <summary>
    /// Проверяет rollback незавершённой мутации, fallback типа события, отсутствие дублей, DLQ и переподключение.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после восстановления видимости товара через настоящий consumer.</returns>
    [Fact]
    public async Task WorkerRetriesAtomicallyUpdatesHttpVisibilityAndReconnectsAsync()
    {
        await using var api = new CatalogApiTestHost();
        await using var rabbit = TestInfrastructure.RabbitMq();
        await Task.WhenAll(api.StartAsync(), rabbit.StartAsync());
        var amqp = new Uri(rabbit.GetConnectionString());
        var credentials = amqp.UserInfo.Split(':', 2);
        var address = new UriBuilder(amqp) { UserName = "", Password = "" }.Uri;
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddCatalogProjectionWorker(api.ConnectionString, options =>
        {
            options.Address = address;
            options.Username = Uri.UnescapeDataString(credentials[0]);
            options.Password = Uri.UnescapeDataString(credentials[1]);
            options.ReconnectDelay = TimeSpan.FromMilliseconds(100);
            options.RetryStages = new Dictionary<string, int> { ["retry.fast"] = 100, ["retry.slow"] = 100 };
        });
        builder.Services.AddSingleton<ProjectionFailureProbe>();
        builder.Services.AddScoped<PostgresOwnerReadModel>();
        builder.Services.AddScoped<IOwnerReadModel, FailingOwnerReadModel>();
        using var host = builder.Build();
        var probe = host.Services.GetRequiredService<ProjectionFailureProbe>();
        probe.Version = 50;
        await host.StartAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await host.Services.GetRequiredService<CatalogOwnerProjectionWorker>().Started.WaitAsync(deadline.Token);
        using var http = api.Client();
        var owner = Guid.NewGuid();
        api.Users[owner] = ("user", true);
        await api.GrantAsync(owner);
        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/v1/products")
        {
            Content = JsonContent.Create(new { name = "Product", category = "Category", price = 1 })
        };
        create.Headers.Authorization = new AuthenticationHeaderValue("Bearer", api.Token(owner));
        using var response = await http.SendAsync(create, deadline.Token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var product = (await response.Content.ReadFromJsonAsync<JsonElement>(deadline.Token)).GetProperty("data").GetProperty("id").GetGuid();
        var transactions = host.Services.GetRequiredService<ICatalogUnitOfWorkFactory>();
        const string trace = "00-11111111111111111111111111111111-2222222222222222-01";
        var producer = new ConnectionFactory { Uri = amqp, AutomaticRecoveryEnabled = false };
        await using (var connection = await producer.CreateConnectionAsync(deadline.Token))
        await using (var channel = await connection.CreateChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), deadline.Token))
        await using (var observer = await connection.CreateChannelAsync(cancellationToken: deadline.Token))
        {
            await PublishAsync(channel, 10, "user.registered.v1", $"{{\"user_id\":\"{owner}\"}}", true, trace, deadline.Token);
            await WaitForInboxAsync(transactions, 10, deadline.Token);
            await PublishAsync(channel, 80, "user.role_changed.v1", $"{{\"user_id\":\"{owner}\",\"role\":\"admin\"}}", true, trace, deadline.Token);
            await WaitForInboxAsync(transactions, 80, deadline.Token);
            // На первой попытке AMQP Type отсутствует; после retry routing key уже не является именем события.
            await PublishAsync(channel, 50, "user.deactivated.v1", $"{{\"user_id\":\"{owner}\"}}", false, trace, deadline.Token);
            await probe.Written.Task.WaitAsync(deadline.Token);
            await using (var uncommitted = await transactions.BeginAsync(cancellationToken: deadline.Token))
            {
                Assert.True((await uncommitted.Owners.GetAsync(owner, deadline.Token))!.IsActive);
                Assert.Null(await uncommitted.IdentityEvents.GetAsync(50, deadline.Token));
            }
            probe.Release.TrySetResult();
            await WaitForInboxAsync(transactions, 50, deadline.Token);
            await using (var verified = await transactions.BeginAsync(cancellationToken: deadline.Token))
            {
                var snapshot = (await verified.Owners.GetAsync(owner, deadline.Token))!;
                Assert.Equal("admin", snapshot.Role);
                Assert.False(snapshot.IsActive);
                Assert.Equal(80, snapshot.LastAppliedOutboxId);
                var inbox = (await verified.IdentityEvents.GetAsync(50, deadline.Token))!;
                using var context = JsonDocument.Parse(inbox.TraceContext!);
                Assert.Equal(trace, context.RootElement.GetProperty("traceparent").GetString());
                Assert.False(context.RootElement.TryGetProperty("Authorization", out _));
                Assert.Equal("user.deactivated.v1", inbox.EventType);
            }
            using var hidden = await http.GetAsync($"/api/v1/products/{product}", deadline.Token);
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            using var list = await http.GetAsync("/api/v1/products", deadline.Token);
            Assert.Empty((await list.Content.ReadFromJsonAsync<JsonElement>(deadline.Token)).GetProperty("data").EnumerateArray());
            await PublishAsync(channel, 50, "user.activated.v1", $"{{\"user_id\":\"{owner}\"}}", true, trace, deadline.Token);
            await PublishAsync(channel, 81, "user.role_changed.v1", $"{{\"user_id\":\"{owner}\",\"role\":\"admin\"}}", true, trace, deadline.Token);
            await WaitForInboxAsync(transactions, 81, deadline.Token);
            await using (var duplicated = await transactions.BeginAsync(cancellationToken: deadline.Token))
            {
                Assert.False((await duplicated.Owners.GetAsync(owner, deadline.Token))!.IsActive);
            }
            await PublishAsync(channel, 82, "user.password_changed.v1", $"{{\"user_id\":\"{owner}\",\"is_active\":true,\"role\":\"user\"}}", true, trace, deadline.Token);
            await WaitForInboxAsync(transactions, 82, deadline.Token);
            await using (var passwordOnly = await transactions.BeginAsync(cancellationToken: deadline.Token))
            {
                var unchanged = (await passwordOnly.Owners.GetAsync(owner, deadline.Token))!;
                Assert.False(unchanged.IsActive);
                Assert.Equal("admin", unchanged.Role);
            }
            var poison = $"{{\"user_id\":\"{owner}\"}}";
            await PublishAsync(channel, 60, "user.role_changed.v1", poison, true, trace, deadline.Token);
            BasicGetResult? dead;
            do
            {
                dead = await observer.BasicGetAsync("catalog.user-events.dlq", false, deadline.Token);
                if (dead is null) { await Task.Delay(25, deadline.Token); }
            } while (dead is null);
            Assert.Equal("60", dead.BasicProperties.MessageId);
            Assert.Equal("projection-60", dead.BasicProperties.CorrelationId);
            Assert.Equal(1700000000, dead.BasicProperties.Timestamp.UnixTime);
            Assert.Equal(poison, Encoding.UTF8.GetString(dead.Body.Span));
            await observer.BasicAckAsync(dead.DeliveryTag, false, deadline.Token);
            await using var noPoison = await transactions.BeginAsync(cancellationToken: deadline.Token);
            Assert.Null(await noPoison.IdentityEvents.GetAsync(60, deadline.Token));
        }
        var stopped = await rabbit.ExecAsync(["rabbitmqctl", "stop_app"], deadline.Token);
        Assert.Equal(0, stopped.ExitCode);
        var restarted = await rabbit.ExecAsync(["rabbitmqctl", "start_app"], deadline.Token);
        Assert.Equal(0, restarted.ExitCode);
        await using (var connection = await producer.CreateConnectionAsync(deadline.Token))
        await using (var channel = await connection.CreateChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), deadline.Token))
        {
            await PublishAsync(channel, 90, "user.activated.v1", $"{{\"user_id\":\"{owner}\"}}", true, trace, deadline.Token);
            await WaitForInboxAsync(transactions, 90, deadline.Token);
        }
        using var visible = await http.GetAsync($"/api/v1/products/{product}", deadline.Token);
        Assert.Equal(HttpStatusCode.OK, visible.StatusCode);
        await using (var connection = await producer.CreateConnectionAsync(deadline.Token))
        await using (var channel = await connection.CreateChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), deadline.Token))
        {
            await PublishAsync(channel, 95, "user.deleted.v1", $"{{\"user_id\":\"{owner}\",\"is_active\":true}}", true, trace, deadline.Token);
            await WaitForInboxAsync(transactions, 95, deadline.Token);
            await PublishAsync(channel, 94, "user.activated.v1", $"{{\"user_id\":\"{owner}\"}}", true, trace, deadline.Token);
            await WaitForInboxAsync(transactions, 94, deadline.Token);
        }
        using var deletedOwner = await http.GetAsync($"/api/v1/products/{product}", deadline.Token);
        Assert.Equal(HttpStatusCode.NotFound, deletedOwner.StatusCode);
        await host.StopAsync(deadline.Token);
    }

    /// <summary>
    /// Проверяет отдельный процесс миграции worker без настроек брокера и без запуска потребления.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после применения всех миграций новой базы.</returns>
    [Fact]
    public async Task MigrationCommandDoesNotRequireRabbitMqAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        var testAssembly = typeof(CatalogProjectionWorkerIntegrationTests).Assembly.Location;
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add("--runtimeconfig");
        start.ArgumentList.Add(Path.ChangeExtension(testAssembly, ".runtimeconfig.json"));
        start.ArgumentList.Add("--depsfile");
        start.ArgumentList.Add(Path.ChangeExtension(testAssembly, ".deps.json"));
        start.ArgumentList.Add(typeof(ProductsFlow.Catalog.Host.Migrator.Inject).Assembly.Location);
        start.ArgumentList.Add("--migrate");
        start.Environment["CatalogMigrator__PersistenceProvider"] = "PostgresLegacy";
        start.Environment["ConnectionStrings__Catalog"] = postgres.GetConnectionString();
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("RabbitMq__", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(name);
        }
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); }
            throw;
        }
        Assert.True(process.ExitCode == 0, await errors + await output);
        await using var context = new CatalogDbContext(new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql(postgres.GetConnectionString()).Options);
        Assert.Contains(await context.Database.GetAppliedMigrationsAsync(), name => name.EndsWith("IdentityEventInbox", StringComparison.Ordinal));
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
    }

    private async Task PublishAsync(IChannel channel, long id, string type, string body, bool includeType, string trace, CancellationToken ct)
    {
        var properties = new BasicProperties
        {
            MessageId = id.ToString(System.Globalization.CultureInfo.InvariantCulture), Type = includeType ? type : null,
            ContentType = "application/json", DeliveryMode = DeliveryModes.Persistent, CorrelationId = $"projection-{id}",
            Timestamp = new AmqpTimestamp(1700000000), Headers = new Dictionary<string, object?> { ["traceparent"] = trace, ["Authorization"] = "not-for-inbox" }
        };
        await channel.BasicPublishAsync(Outbox.EventsExchange, type, true, properties, Encoding.UTF8.GetBytes(body), ct);
    }

    private async Task WaitForInboxAsync(ICatalogUnitOfWorkFactory transactions, long id, CancellationToken ct)
    {
        while (true)
        {
            await using var unit = await transactions.BeginAsync(cancellationToken: ct);
            if (await unit.IdentityEvents.GetAsync(id, ct) is not null) { return; }
            await Task.Delay(25, ct);
        }
    }
}
