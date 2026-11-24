using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Catalog.OutboxWorker;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.TestSupport.Containers;
using RabbitMQ.Client;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверяет отдельный издатель Catalog на настоящих PostgreSQL и RabbitMQ.
/// </summary>
public sealed class CatalogOutboxWorkerIntegrationTests
{
    /// <summary>
    /// Проверяет публикацию после commit, создание очереди до поискового consumer и восстановление после сбоя брокера.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки доставки и состояния outbox.</returns>
    [Fact]
    public async Task PublishesCommittedEventsWithEnvelopeAndReconnectsAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await using var postgres = TestInfrastructure.PostgreSql();
        await using var rabbit = TestInfrastructure.RabbitMq();
        await Task.WhenAll(postgres.StartAsync(deadline.Token), rabbit.StartAsync(deadline.Token));
        using var host = await CreateHostAsync(postgres.GetConnectionString(), rabbit.GetConnectionString(), deadline.Token);
        var transactions = host.Services.GetRequiredService<ICatalogUnitOfWorkFactory>();
        const string trace = "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01";
        await using var unit = await transactions.BeginAsync(
            traceContext: JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["traceparent"] = trace,
                ["Authorization"] = "must-not-leave-outbox"
            }),
            cancellationToken: deadline.Token);
        var product = Product.Create(Guid.NewGuid(), "Before commit", "Description", 25.5m, "Books", Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.True(product.IsSuccess);
        Assert.True((await unit.Products.AddAsync(product.Value, deadline.Token)).IsSuccess);
        await host.StartAsync(deadline.Token);
        await host.Services.GetRequiredService<CatalogOutboxWorker>().Started.WaitAsync(deadline.Token);
        var broker = new ConnectionFactory { Uri = new Uri(rabbit.GetConnectionString()), AutomaticRecoveryEnabled = false };
        await using (var connection = await broker.CreateConnectionAsync(deadline.Token))
        await using (var channel = await connection.CreateChannelAsync(cancellationToken: deadline.Token))
        {
            await Task.Delay(200, deadline.Token);
            Assert.Null(await channel.BasicGetAsync("catalog.search-events", true, deadline.Token));
            await unit.CommitAsync(deadline.Token);
            var delivered = await WaitForDeliveryAsync(channel, deadline.Token);
            Assert.Equal("product.created.v2", delivered.BasicProperties.Type);
            Assert.Equal("product.created.v2", delivered.RoutingKey);
            Assert.Equal(DeliveryModes.Persistent, delivered.BasicProperties.DeliveryMode);
            Assert.Equal("application/json", delivered.BasicProperties.ContentType);
            Assert.True(delivered.BasicProperties.Timestamp.UnixTime > 0);
            using var payload = JsonDocument.Parse(delivered.Body);
            Assert.Contains(product.Value.Id.ToString(), payload.RootElement.GetRawText());
            Assert.NotNull(delivered.BasicProperties.Headers);
            Assert.Equal(trace, Encoding.UTF8.GetString(Assert.IsType<byte[]>(delivered.BasicProperties.Headers["traceparent"])));
            Assert.False(delivered.BasicProperties.Headers.ContainsKey("Authorization"));
            var saved = await WaitForRowAsync(postgres.GetConnectionString(), row => row.AggregateId == product.Value.Id.Value && row.PublishedAt != null, deadline.Token);
            Assert.Equal(saved.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), delivered.BasicProperties.MessageId);
            Assert.Equal(0, saved.Attempts);
        }
        var stopped = await rabbit.ExecAsync(["rabbitmqctl", "stop_app"], deadline.Token);
        Assert.Equal(0, stopped.ExitCode);
        var afterDisconnect = await CreateProductAsync(transactions, "After disconnect", deadline.Token);
        await using (var probe = Probe(postgres.GetConnectionString()))
        {
            Assert.Null((await probe.Events.SingleAsync(row => row.AggregateId == afterDisconnect, deadline.Token)).PublishedAt);
        }
        var restarted = await rabbit.ExecAsync(["rabbitmqctl", "start_app"], deadline.Token);
        Assert.Equal(0, restarted.ExitCode);
        await using (var connection = await broker.CreateConnectionAsync(deadline.Token))
        await using (var channel = await connection.CreateChannelAsync(cancellationToken: deadline.Token))
        {
            var delivered = await WaitForDeliveryAsync(channel, deadline.Token);
            Assert.Contains(afterDisconnect.ToString(), Encoding.UTF8.GetString(delivered.Body.Span));
            await WaitForRowAsync(postgres.GetConnectionString(), row => row.AggregateId == afterDisconnect && row.PublishedAt != null, deadline.Token);
        }
        await host.StopAsync(deadline.Token);
    }

    /// <summary>
    /// Проверяет отсутствие published_at без маршрута и успешную повторную отправку после появления подписчика.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после подтверждённого повтора.</returns>
    [Fact]
    public async Task UnroutableEventKeepsBackoffUntilRouteExistsAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var postgres = TestInfrastructure.PostgreSql();
        await using var rabbit = TestInfrastructure.RabbitMq();
        await Task.WhenAll(postgres.StartAsync(deadline.Token), rabbit.StartAsync(deadline.Token));
        using var host = await CreateHostAsync(postgres.GetConnectionString(), rabbit.GetConnectionString(), deadline.Token);
        var product = await CreateProductAsync(host.Services.GetRequiredService<ICatalogUnitOfWorkFactory>(), "Unrouted", deadline.Token);
        await using (var probe = Probe(postgres.GetConnectionString()))
        {
            await probe.Events.Where(row => row.AggregateId == product).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.EventType, "unrouted.v1"), deadline.Token);
        }
        await host.StartAsync(deadline.Token);
        var failed = await WaitForRowAsync(postgres.GetConnectionString(), row => row.AggregateId == product && row.Attempts > 0, deadline.Token);
        Assert.Null(failed.PublishedAt);
        Assert.NotNull(failed.NextAttemptAt);
        Assert.True(failed.NextAttemptAt > DateTimeOffset.UtcNow);
        var broker = new ConnectionFactory { Uri = new Uri(rabbit.GetConnectionString()) };
        await using var connection = await broker.CreateConnectionAsync(deadline.Token);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: deadline.Token);
        await channel.QueueDeclareAsync("outbox-test-route", true, false, false, cancellationToken: deadline.Token);
        await channel.QueueBindAsync("outbox-test-route", Outbox.EventsExchange, "unrouted.v1", cancellationToken: deadline.Token);
        var delivered = await WaitForDeliveryAsync(channel, deadline.Token, "outbox-test-route");
        Assert.Equal("unrouted.v1", delivered.BasicProperties.Type);
        var published = await WaitForRowAsync(postgres.GetConnectionString(), row => row.AggregateId == product && row.PublishedAt != null, deadline.Token);
        Assert.True(published.Attempts >= 1);
        await host.StopAsync(deadline.Token);
    }

    /// <summary>
    /// Проверяет пропуск строки, заблокированной другим издателем, и её отправку после освобождения транзакции.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после доставки обоих событий без взаимной блокировки.</returns>
    [Fact]
    public async Task SkipsRowsClaimedByAnotherPublisherAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var postgres = TestInfrastructure.PostgreSql();
        await using var rabbit = TestInfrastructure.RabbitMq();
        await Task.WhenAll(postgres.StartAsync(deadline.Token), rabbit.StartAsync(deadline.Token));
        using var host = await CreateHostAsync(postgres.GetConnectionString(), rabbit.GetConnectionString(), deadline.Token);
        var transactions = host.Services.GetRequiredService<ICatalogUnitOfWorkFactory>();
        var first = await CreateProductAsync(transactions, "Held", deadline.Token);
        var second = await CreateProductAsync(transactions, "Available", deadline.Token);
        var outbox = host.Services.GetRequiredService<IOutboxTransactionFactory>();
        var held = await outbox.BeginAsync(deadline.Token);
        try
        {
            var claimed = await held.ClaimUnpublishedAsync(1, DateTimeOffset.UtcNow, deadline.Token);
            Assert.Equal(first, Assert.Single(claimed).AggregateId);
            await host.StartAsync(deadline.Token);
            var broker = new ConnectionFactory { Uri = new Uri(rabbit.GetConnectionString()) };
            await host.Services.GetRequiredService<CatalogOutboxWorker>().Started.WaitAsync(deadline.Token);
            await using var connection = await broker.CreateConnectionAsync(deadline.Token);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: deadline.Token);
            var delivered = await WaitForDeliveryAsync(channel, deadline.Token);
            Assert.Contains(second.ToString(), Encoding.UTF8.GetString(delivered.Body.Span));
            await WaitForRowAsync(postgres.GetConnectionString(), row => row.AggregateId == second && row.PublishedAt != null, deadline.Token);
        }
        finally
        {
            await held.DisposeAsync();
        }
        var producer = new ConnectionFactory { Uri = new Uri(rabbit.GetConnectionString()) };
        await using (var connection = await producer.CreateConnectionAsync(deadline.Token))
        await using (var channel = await connection.CreateChannelAsync(cancellationToken: deadline.Token))
        {
            var delivered = await WaitForDeliveryAsync(channel, deadline.Token);
            Assert.Contains(first.ToString(), Encoding.UTF8.GetString(delivered.Body.Span));
            await WaitForRowAsync(postgres.GetConnectionString(), row => row.AggregateId == first && row.PublishedAt != null, deadline.Token);
        }
        await host.StopAsync(deadline.Token);
    }

    /// <summary>
    /// Проверяет откат всего пакета и освобождение блокировок после отмены второй отправки.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после повторного получения обеих строк.</returns>
    [Fact]
    public async Task CancellationRollsBackPartlyConfirmedBatchAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync(deadline.Token);
        using var host = await CreateHostAsync(postgres.GetConnectionString(), "amqp://guest:guest@localhost:5672/", deadline.Token);
        var transactions = host.Services.GetRequiredService<ICatalogUnitOfWorkFactory>();
        await CreateProductAsync(transactions, "First", deadline.Token);
        await CreateProductAsync(transactions, "Second", deadline.Token);
        var transport = new InterruptedBatchTransport();
        var publisher = host.Services.GetRequiredService<CatalogOutboxPublisherFactory>().Create(transport);
        using var interrupted = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var run = publisher.RunOnceAsync(interrupted.Token);
        await transport.Blocked.WaitAsync(deadline.Token);
        await interrupted.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await using (var probe = Probe(postgres.GetConnectionString()))
        {
            var rows = await probe.Events.AsNoTracking().ToArrayAsync(deadline.Token);
            Assert.Equal(2, rows.Length);
            Assert.All(rows, row =>
            {
                Assert.Null(row.PublishedAt);
                Assert.Equal(0, row.Attempts);
                Assert.Null(row.NextAttemptAt);
            });
        }
        await using var retried = await host.Services.GetRequiredService<IOutboxTransactionFactory>().BeginAsync(deadline.Token);
        Assert.Equal(2, (await retried.ClaimUnpublishedAsync(10, DateTimeOffset.UtcNow, deadline.Token)).Count);
    }

    /// <summary>
    /// Проверяет отдельный процесс миграции издателя без настроек RabbitMQ.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки применённой схемы.</returns>
    [Fact]
    public async Task MigrationCommandDoesNotRequireBrokerAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        var testAssembly = typeof(CatalogOutboxWorkerIntegrationTests).Assembly.Location;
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
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Contains(await context.Database.GetAppliedMigrationsAsync(), name => name.EndsWith("IdentityEventInbox", StringComparison.Ordinal));
    }

    private async Task<IHost> CreateHostAsync(string database, string rabbit, CancellationToken ct)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        var credentials = new Uri(rabbit).UserInfo.Split(':', 2);
        builder.Services.AddCatalogOutboxWorker(database, options =>
        {
            options.Address = new UriBuilder(rabbit) { UserName = "", Password = "" }.Uri;
            options.Username = Uri.UnescapeDataString(credentials[0]);
            options.Password = Uri.UnescapeDataString(credentials[1]);
            options.PollInterval = TimeSpan.FromMilliseconds(30);
            options.ReconnectDelay = TimeSpan.FromMilliseconds(100);
            options.PublishTimeout = TimeSpan.FromSeconds(1);
        });
        var host = builder.Build();
        try
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.MigrateAsync(ct);
            return host;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    private async Task<Guid> CreateProductAsync(ICatalogUnitOfWorkFactory transactions, string name, CancellationToken ct)
    {
        await using var unit = await transactions.BeginAsync(cancellationToken: ct);
        var product = Product.Create(Guid.NewGuid(), name, "Description", 5m, "Books", Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.True(product.IsSuccess);
        Assert.True((await unit.Products.AddAsync(product.Value, ct)).IsSuccess);
        await unit.CommitAsync(ct);
        return product.Value.Id.Value;
    }

    private CatalogOutboxProbeContext Probe(string database) => new(new DbContextOptionsBuilder<CatalogOutboxProbeContext>().UseNpgsql(database).Options);

    private async Task<CatalogOutboxProbeRow> WaitForRowAsync(string database, Func<CatalogOutboxProbeRow, bool> predicate, CancellationToken ct)
    {
        while (true)
        {
            await using var context = Probe(database);
            var rows = await context.Events.AsNoTracking().ToArrayAsync(ct);
            if (rows.SingleOrDefault(predicate) is { } row) { return row; }
            await Task.Delay(30, ct);
        }
    }

    private async Task<BasicGetResult> WaitForDeliveryAsync(IChannel channel, CancellationToken ct, string queue = "catalog.search-events")
    {
        while (true)
        {
            if (await channel.BasicGetAsync(queue, true, ct) is { } delivery) { return delivery; }
            await Task.Delay(30, ct);
        }
    }
}
