using System.Collections.Concurrent;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ProductsFlow.Inventory.Application;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Inventory.Infrastructure;
using ProductsFlow.Inventory.Infrastructure.Persistence;
using ProductsFlow.Inventory.Worker;
using ProductsFlow.Inventory.Worker.Persistence;
using ProductsFlow.Order.Contracts.Sagas;
using ProductsFlow.Order.Sagas;
using ProductsFlow.Order.Sagas.Persistence;
using ProductsFlow.Order.Sagas.Timeouts;
using ProductsFlow.TestSupport.Containers;
using RabbitMQ.Client;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверки доменных правил и контрактов: MassTransitOrderSagaIntegration.
/// </summary>
public class MassTransitOrderSagaIntegrationTests
{
    /// <summary>
    /// Проверяет откат bus outbox и доставку зафиксированных сообщений после перезапуска.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task BusOutboxRollsBackAndDeliversCommittedMessagesAfterRestartAsync()
    {
        await using var fixture = await SagaFixture.StartAsync();
        var abortedOrder = Guid.NewGuid();
        await using (var scope = fixture.Host.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<OrderSagaDbContext>();
            await using var transaction = await database.Database.BeginTransactionAsync();
            await scope.ServiceProvider.GetRequiredService<IPublishEndpoint>().Publish(
                new StartOrderSaga(abortedOrder, [new(Guid.NewGuid(), 1, 100)], "test-token"));
            await database.SaveChangesAsync();
        }
        Assert.Null(await fixture.StateAsync(abortedOrder));
        await fixture.Host.Services.GetRequiredService<IBusControl>().StopAsync();
        var committedOrder = Guid.NewGuid();
        await using (var scope = fixture.Host.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<OrderSagaDbContext>();
            await scope.ServiceProvider.GetRequiredService<IPublishEndpoint>().Publish(
                new StartOrderSaga(committedOrder, [new(Guid.NewGuid(), 1, 100)], "test-token"));
            await database.SaveChangesAsync();
            Assert.True(await database.Set<OutboxMessage>().AnyAsync());
        }
        await fixture.RestartAsync();
        await fixture.WaitInventoryCommandAsync(committedOrder, OrderSagaCommandKind.ReserveInventory);
        Assert.Null(await fixture.StateAsync(abortedOrder));
    }

    /// <summary>
    /// Проверяет завершение частичного заказа и отсутствие повторных команд при дубликатах.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task PartialReservationCompletesAndDuplicatesDoNotRepeatCommandsAsync()
    {
        await using var fixture = await SagaFixture.StartAsync();
        var orderId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var authorization = Guid.NewGuid();
        await fixture.Bus.Publish(new StartOrderSaga(orderId,
            [new(productId, 2, 150), new(Guid.NewGuid(), 1, 900)], "test-token"));
        await fixture.WaitInventoryCommandAsync(orderId, OrderSagaCommandKind.ReserveInventory);
        var messageId = Guid.NewGuid();
        await fixture.Bus.Publish(new OrderInventoryReserved(orderId, [productId]), context => context.MessageId = messageId);
        await fixture.Bus.Publish(new OrderInventoryReserved(orderId, [productId]), context => context.MessageId = messageId);
        await fixture.WaitAsync(async () =>
        {
            await using var scope = fixture.Host.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<OrderSagaDbContext>().Set<InboxState>()
                .AnyAsync(inbox => inbox.MessageId == messageId && inbox.ReceiveCount >= 2);
        });
        var authorize = await fixture.WaitCommandAsync(orderId, OrderSagaCommandKind.AuthorizePayment);
        Assert.Equal(300, authorize.AmountKopecks);
        Assert.Equal("test-token", authorize.PaymentMethodToken);
        await fixture.Bus.Publish(new OrderPaymentAuthorized(orderId, authorization));
        await fixture.WaitInventoryCommandAsync(orderId, OrderSagaCommandKind.AllocateInventory);
        await fixture.Bus.Publish(new OrderInventoryAllocated(orderId));
        await fixture.WaitCommandAsync(orderId, OrderSagaCommandKind.CapturePayment);
        await fixture.Bus.Publish(new OrderPaymentCaptured(orderId, Guid.NewGuid()));
        await fixture.Bus.Publish(new OrderPaymentCaptured(orderId, authorization));
        var completed = await fixture.WaitStateAsync(orderId, "Completed");
        Assert.True(completed.IsTerminal);
        Assert.Null(completed.PaymentMethodToken);
        Assert.Equal("[]", completed.LinesJson);
        Assert.Single(fixture.Commands, command => command.CorrelationId == orderId && command.Kind == OrderSagaCommandKind.AuthorizePayment);
        Assert.DoesNotContain(fixture.InventoryCommands, command => command.Kind == OrderSagaCommandKind.ReleaseInventory);
        Assert.DoesNotContain(fixture.Commands, command => command.Kind == OrderSagaCommandKind.VoidPayment);
    }

    /// <summary>
    /// Проверяет ожидание двух компенсаций, версии освобождения и отмену поздней авторизации.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task CancellationWaitsForBothCompensationsAndVoidsLateAuthorizationAsync()
    {
        await using var fixture = await SagaFixture.StartAsync();
        var orderId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var authorization = Guid.NewGuid();
        await fixture.StartAndAuthorizeAsync(orderId, productId, authorization);
        await fixture.Bus.Publish(new CancelOrderSaga(orderId));
        await fixture.WaitInventoryCommandAsync(orderId, OrderSagaCommandKind.ReleaseInventory);
        await fixture.WaitCommandAsync(orderId, OrderSagaCommandKind.VoidPayment);
        await fixture.Bus.Publish(new OrderInventoryReleased(orderId));
        await fixture.WaitAsync(async () => (await fixture.StateAsync(orderId)) is { ReleaseConfirmed: true, IsTerminal: false });
        await fixture.Bus.Publish(new OrderPaymentVoided(orderId, authorization));
        await fixture.WaitStateAsync(orderId, "Cancelled");
        await fixture.Bus.Publish(new OrderInventoryAllocated(orderId));
        await fixture.WaitAsync(() => Task.FromResult(fixture.InventoryCommands.Any(command => command.CorrelationId == orderId
            && command.Kind == OrderSagaCommandKind.ReleaseInventory && command.CompensationVersion == 1)));
        var releases = fixture.InventoryCommands.Where(command => command.CorrelationId == orderId
            && command.Kind == OrderSagaCommandKind.ReleaseInventory).ToArray();
        Assert.NotEqual(releases[0].IdempotencyKey, releases[^1].IdempotencyKey);
        var staleConfirmation = Guid.NewGuid();
        await fixture.Bus.Publish(new OrderInventoryReleased(orderId, 0), context => context.MessageId = staleConfirmation);
        await fixture.WaitAsync(async () =>
        {
            await using var scope = fixture.Host.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<OrderSagaDbContext>().Set<InboxState>()
                .AnyAsync(inbox => inbox.MessageId == staleConfirmation && inbox.Delivered != null);
        });
        Assert.Equal("Compensating", (await fixture.StateAsync(orderId))!.CurrentState);
        await fixture.Bus.Publish(new OrderInventoryReleased(orderId, 1));
        await fixture.WaitStateAsync(orderId, "Cancelled");

        var lateOrder = Guid.NewGuid();
        await fixture.Bus.Publish(new StartOrderSaga(lateOrder, [new(productId, 1, 100)], "test-token"));
        await fixture.WaitInventoryCommandAsync(lateOrder, OrderSagaCommandKind.ReserveInventory);
        await fixture.Bus.Publish(new OrderInventoryReserved(lateOrder, [productId]));
        await fixture.WaitCommandAsync(lateOrder, OrderSagaCommandKind.AuthorizePayment);
        await fixture.Bus.Publish(new CancelOrderSaga(lateOrder));
        await fixture.WaitInventoryCommandAsync(lateOrder, OrderSagaCommandKind.ReleaseInventory);
        await fixture.Bus.Publish(new OrderInventoryReleased(lateOrder));
        await fixture.WaitStateAsync(lateOrder, "Cancelled");
        await fixture.Bus.Publish(new OrderPaymentAuthorized(lateOrder, authorization));
        await fixture.WaitCommandAsync(lateOrder, OrderSagaCommandKind.VoidPayment);
        await fixture.WaitStateAsync(lateOrder, "Compensating");
        await fixture.Bus.Publish(new OrderPaymentVoided(lateOrder, authorization));
        await fixture.WaitStateAsync(lateOrder, "Cancelled");
    }

    /// <summary>
    /// Проверяет компенсацию только после подтверждённого отсутствия списания.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task DefinitivelyMissingCaptureCompensatesAfterReconciliationAsync()
    {
        await using var fixture = await SagaFixture.StartAsync();
        var orderId = Guid.NewGuid();
        var authorization = Guid.NewGuid();
        await fixture.StartAndAuthorizeAsync(orderId, Guid.NewGuid(), authorization);
        await fixture.Bus.Publish(new OrderInventoryAllocated(orderId));
        await fixture.WaitCommandAsync(orderId, OrderSagaCommandKind.CapturePayment);
        var pending = (await fixture.StateAsync(orderId))!;
        fixture.Clock.Advance(TimeSpan.FromMinutes(6));
        await fixture.Bus.Publish(new OrderSagaTimeout(orderId, pending.TimeoutId));
        await fixture.WaitCommandAsync(orderId, OrderSagaCommandKind.ReconcileCapture);
        await fixture.Bus.Publish(new OrderCaptureReconciled(orderId, authorization, CaptureReconciliationOutcome.NotCaptured));
        await fixture.WaitInventoryCommandAsync(orderId, OrderSagaCommandKind.ReleaseInventory);
        await fixture.WaitCommandAsync(orderId, OrderSagaCommandKind.VoidPayment);
        await fixture.Bus.Publish(new OrderInventoryReleased(orderId));
        await fixture.Bus.Publish(new OrderPaymentVoided(orderId, authorization));
        Assert.Equal("CAPTURE_NOT_COMPLETED", (await fixture.WaitStateAsync(orderId, "Failed")).FailureReason);
    }

    /// <summary>
    /// Проверяет восстановление таймера после перезапуска и сверку вместо слепой компенсации списания.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task PersistedTimeoutSurvivesRestartAndCaptureTimeoutRequestsReconciliationAsync()
    {
        await using var fixture = await SagaFixture.StartAsync();
        var orderId = Guid.NewGuid();
        var product = Guid.NewGuid();
        var authorization = Guid.NewGuid();
        await fixture.StartAndAuthorizeAsync(orderId, product, authorization);
        await fixture.Bus.Publish(new OrderInventoryAllocated(orderId));
        await fixture.WaitCommandAsync(orderId, OrderSagaCommandKind.CapturePayment);
        var beforeRestart = await fixture.StateAsync(orderId);
        await fixture.RestartAsync();
        Assert.Equal(beforeRestart!.TimeoutId, (await fixture.StateAsync(orderId))!.TimeoutId);
        fixture.Clock.Advance(TimeSpan.FromMinutes(6));
        await using (var scope = fixture.Host.Services.CreateAsyncScope())
        {
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<OrderSagaTimeoutDispatcher>().RunOnceAsync());
        }
        await fixture.WaitCommandAsync(orderId, OrderSagaCommandKind.ReconcileCapture);
        await fixture.Bus.Publish(new CancelOrderSaga(orderId));
        await fixture.Bus.Publish(new OrderSagaTimeout(orderId, beforeRestart.TimeoutId));
        await fixture.Bus.Publish(new OrderPaymentCaptured(orderId, authorization));
        await fixture.WaitStateAsync(orderId, "Completed");
        Assert.DoesNotContain(fixture.InventoryCommands, command => command.Kind == OrderSagaCommandKind.ReleaseInventory);
        Assert.DoesNotContain(fixture.Commands, command => command.Kind == OrderSagaCommandKind.VoidPayment);
    }

    /// <summary>
    /// Проверяет, что Inventory подтверждает операции саги только после фиксации резерва и складских остатков.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, завершающаяся после проверки выделения, дубля и освобождения.</returns>
    [Fact]
    public async Task InventoryWorkerCommitsReservationAllocationAndReleaseAsync()
    {
        await using var fixture = await SagaFixture.StartAsync(withInventory: true);
        var factory = fixture.InventoryServices.GetRequiredService<IInventoryUnitOfWorkFactory>();
        var productId = Guid.NewGuid();
        var unavailableProductId = Guid.NewGuid();
        await SeedStockAsync(factory, productId);

        var orderId = Guid.NewGuid();
        var startMessageId = Guid.NewGuid();
        await fixture.Bus.Publish(new StartOrderSaga(orderId,
            [new(productId, 2, 100), new(unavailableProductId, 1, 300)], "test-token"),
            context => context.MessageId = startMessageId);
        await fixture.WaitAsync(async () =>
        {
            await using var scope = fixture.Host.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<OrderSagaDbContext>();
            return await database.Set<InboxState>().AnyAsync(entry =>
                entry.MessageId == startMessageId && entry.Delivered != null);
        });
        await fixture.StartInventoryAsync();

        var payment = await fixture.WaitCommandAsync(orderId, OrderSagaCommandKind.AuthorizePayment);
        Assert.Equal(200, payment.AmountKopecks);
        await using (var unitOfWork = await factory.BeginAsync())
        {
            var reservation = await unitOfWork.Reservations.GetByOrderIdAsync(orderId);
            Assert.Equal(ReservationStatus.Active, reservation!.Status);
            Assert.Equal(2, (await unitOfWork.Inventory.GetByProductIdAsync(productId))!.Reserved);
        }

        var authorizationId = Guid.NewGuid();
        await fixture.Bus.Publish(new OrderPaymentAuthorized(orderId, authorizationId));
        await fixture.WaitCommandAsync(orderId, OrderSagaCommandKind.CapturePayment);
        await using (var unitOfWork = await factory.BeginAsync())
        {
            var reservation = await unitOfWork.Reservations.GetByOrderIdAsync(orderId);
            Assert.Equal(ReservationStatus.Allocated, reservation!.Status);
        }

        var release = new OrderInventoryCommand(orderId, OrderSagaCommandKind.ReleaseInventory, null, 7);
        var messageId = Guid.NewGuid();
        var endpoint = await fixture.Bus.GetSendEndpoint(new Uri($"queue:{OrderInventoryCommand.QueueName}"));
        await endpoint.Send(release, context => context.MessageId = messageId);
        await fixture.WaitAsync(() => Task.FromResult(fixture.InventoryReleases.Any(
            response => response.CorrelationId == orderId && response.CompensationVersion == 7)));

        await endpoint.Send(release, context => context.MessageId = messageId);
        await endpoint.Send(release with { CompensationVersion = 8 });
        await fixture.WaitAsync(() => Task.FromResult(fixture.InventoryReleases.Any(
            response => response.CorrelationId == orderId && response.CompensationVersion == 8)));
        Assert.Single(fixture.InventoryReleases, response =>
            response.CorrelationId == orderId && response.CompensationVersion == 7);

        await using (var unitOfWork = await factory.BeginAsync())
        {
            var reservation = await unitOfWork.Reservations.GetByOrderIdAsync(orderId);
            Assert.Equal(ReservationStatus.Released, reservation!.Status);
            Assert.Equal(0, (await unitOfWork.Inventory.GetByProductIdAsync(productId))!.Reserved);
        }
    }

    /// <summary>
    /// Проверяет компенсацию саги, если срок резерва истёк до выделения товаров.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, завершающаяся после проверки освобождения и отмены авторизации.</returns>
    [Fact]
    public async Task ExpiredReservationTriggersCompensationWithoutCaptureAsync()
    {
        await using var fixture = await SagaFixture.StartAsync(withInventory: true);
        await fixture.StartInventoryAsync();
        var factory = fixture.InventoryServices.GetRequiredService<IInventoryUnitOfWorkFactory>();
        var productId = Guid.NewGuid();
        await SeedStockAsync(factory, productId);

        var orderId = Guid.NewGuid();
        var authorizationId = Guid.NewGuid();
        await fixture.Bus.Publish(new StartOrderSaga(orderId, [new(productId, 2, 100)], "test-token"));
        await fixture.WaitCommandAsync(orderId, OrderSagaCommandKind.AuthorizePayment);
        fixture.Clock.Advance(TimeSpan.FromMinutes(16));
        await fixture.Bus.Publish(new OrderPaymentAuthorized(orderId, authorizationId));
        var awaitingAllocation = await fixture.WaitStateAsync(orderId, "AwaitingAllocation");

        await fixture.WaitAsync(async () =>
        {
            await using var scope = fixture.InventoryServices.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<InventoryInboxDbContext>();
            return await database.Set<InboxState>().CountAsync(entry => entry.Delivered != null) == 2;
        });

        fixture.Clock.Advance(TimeSpan.FromMinutes(6));
        await fixture.Bus.Publish(new OrderSagaTimeout(orderId, awaitingAllocation.TimeoutId));
        await fixture.WaitCommandAsync(orderId, OrderSagaCommandKind.VoidPayment);
        await fixture.Bus.Publish(new OrderPaymentVoided(orderId, authorizationId));

        var failed = await fixture.WaitStateAsync(orderId, "Failed");
        Assert.Equal("SAGA_TIMED_OUT", failed.FailureReason);
        Assert.DoesNotContain(fixture.Commands, command => command.Kind == OrderSagaCommandKind.CapturePayment);

        await using var unitOfWork = await factory.BeginAsync();
        var reservation = await unitOfWork.Reservations.GetByOrderIdAsync(orderId);
        Assert.Equal(ReservationStatus.Released, reservation!.Status);
        Assert.Equal(0, (await unitOfWork.Inventory.GetByProductIdAsync(productId))!.Reserved);
    }

    private static async Task SeedStockAsync(IInventoryUnitOfWorkFactory factory, Guid productId)
    {
        await using var unitOfWork = await factory.BeginAsync();
        Assert.True(await unitOfWork.Inventory.CreateZeroAsync(productId));
        Assert.True((await unitOfWork.Inventory.AdjustAsync(productId, 5, "Initial stock"))!.Value.IsSuccess);
        await unitOfWork.CommitAsync();
    }

    private sealed class ManualClock : TimeProvider
    {
        private long ticks = DateTimeOffset.UtcNow.UtcTicks;
        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        /// <summary>
        /// Сдвигает тестовые часы на указанный интервал.
        /// </summary>
        /// <param name="duration">Интервал, на который сдвигаются тестовые часы.</param>
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }

    private sealed class SagaFixture : IAsyncDisposable
    {
        private bool hostStarted;
        private IHost? inventoryHost;
        private readonly PostgreSqlContainer postgres = TestInfrastructure.PostgreSql();
        private readonly RabbitMqContainer rabbit = TestInfrastructure.RabbitMq();
        /// <summary>
        /// Управляемые часы для проверки сохранённых таймаутов.
        /// </summary>
        public ManualClock Clock { get; } = new();
        /// <summary>
        /// Команды, принятые тестовым участником саги.
        /// </summary>
        public ConcurrentQueue<OrderSagaCommand> Commands { get; } = new();
        /// <summary>
        /// Складские команды, опубликованные оркестратором.
        /// </summary>
        public ConcurrentQueue<OrderInventoryCommand> InventoryCommands { get; } = new();

        /// <summary>
        /// Подтверждения освобождения с версией компенсации.
        /// </summary>
        public ConcurrentQueue<OrderInventoryReleased> InventoryReleases { get; } = new();

        /// <summary>
        /// Провайдер зависимостей запущенного Inventory.
        /// </summary>
        public IServiceProvider InventoryServices => inventoryHost!.Services;
        /// <summary>
        /// Хост саги, управляемый интеграционным тестом.
        /// </summary>
        public IHost Host { get; private set; } = null!;
        /// <summary>
        /// Шина текущего тестового хоста.
        /// </summary>
        public IBus Bus => Host.Services.GetRequiredService<IBus>();

        /// <summary>
        /// Создаёт изолированные PostgreSQL и RabbitMQ, применяет миграции и запускает тестовый хост.
        /// </summary>
        /// <param name="withInventory">Подключает настоящий worker Inventory к тестовой саге.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — запущенный тестовый хост с изолированными контейнерами.</returns>
        public static async Task<SagaFixture> StartAsync(bool withInventory = false)
        {
            var fixture = new SagaFixture();
            try
            {
                await Task.WhenAll(fixture.postgres.StartAsync(), fixture.rabbit.StartAsync());
                if (withInventory)
                {
                    await fixture.PrepareInventoryAsync();
                }

                fixture.Host = fixture.BuildHost();

                await using (var scope = fixture.Host.Services.CreateAsyncScope())
                {
                    await scope.ServiceProvider.GetRequiredService<OrderSagaDbContext>().Database.MigrateAsync();
                }
                LogContext.ConfigureCurrentLogContext(fixture.Host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("MassTransit"));
                await fixture.Host.StartAsync();
                fixture.hostStarted = true;
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }

        /// <summary>
        /// Пересоздаёт тестовый хост, сохраняя базы состояния и очереди брокера.
        /// </summary>
        /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
        public async Task RestartAsync()
        {
            await Host.StopAsync();
            hostStarted = false;
            Host.Dispose();
            Host = BuildHost();
            LogContext.ConfigureCurrentLogContext(Host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("MassTransit"));
            await Host.StartAsync();
            hostStarted = true;
        }

        private async Task PrepareInventoryAsync()
        {
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
            builder.Services.AddSingleton<TimeProvider>(Clock);
            builder.Services.AddInventoryInbox(postgres.GetConnectionString());
            builder.Services.AddInventoryInfrastructure(postgres.GetConnectionString());
            builder.Services.AddInventoryApplication();
            builder.Services.Configure<MassTransitHostOptions>(options => options.WaitUntilStarted = true);
            builder.Services.AddMassTransit(registration =>
            {
                registration.AddInventoryOrderSagaConsumer();
                registration.UsingRabbitMq((context, bus) =>
                {
                    var connection = new ConnectionFactory { Uri = new Uri(rabbit.GetConnectionString()) };
                    bus.Host(connection.HostName, (ushort)connection.Port, connection.VirtualHost, host =>
                    {
                        host.Username(connection.UserName);
                        host.Password(connection.Password);
                    });
                    bus.ConfigureEndpoints(context);
                });
            });

            inventoryHost = builder.Build();
            await using (var scope = inventoryHost.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.EnsureCreatedAsync();
                await scope.ServiceProvider.GetRequiredService<InventoryInboxDbContext>().Database.MigrateAsync();
            }
        }

        /// <summary>
        /// Запускает подготовленный Inventory после отправки первой складской команды.
        /// </summary>
        /// <returns>Задача <see cref="Task"/>, завершающаяся при готовности транспорта.</returns>
        public async Task StartInventoryAsync()
        {
            await inventoryHost!.StartAsync();
        }

        private IHost BuildHost()
        {
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
            builder.Services.AddSingleton<TimeProvider>(Clock);
            builder.Services.AddOrderSagaPersistence(postgres.GetConnectionString());
            builder.Services.AddMassTransit(registration =>
            {
                registration.SetKebabCaseEndpointNameFormatter();
                registration.AddOrderSagaStateMachine();
                registration.UsingRabbitMq((context, bus) =>
                {
                    var connection = new ConnectionFactory { Uri = new Uri(rabbit.GetConnectionString()) };
                    bus.Host(connection.HostName, (ushort)connection.Port, connection.VirtualHost, host =>
                    {
                        host.Username(connection.UserName);
                        host.Password(connection.Password);
                    });
                    bus.ReceiveEndpoint("test-order-saga-commands", endpoint => endpoint.Handler<OrderSagaCommand>(consume =>
                    {
                        Commands.Enqueue(consume.Message);
                        return Task.CompletedTask;
                    }));
                    if (inventoryHost is null)
                    {
                        bus.ReceiveEndpoint(OrderInventoryCommand.QueueName, endpoint =>
                            endpoint.Handler<OrderInventoryCommand>(consume =>
                            {
                                InventoryCommands.Enqueue(consume.Message);
                                return Task.CompletedTask;
                            }));
                    }

                    bus.ReceiveEndpoint("test-order-saga-releases", endpoint =>
                        endpoint.Handler<OrderInventoryReleased>(consume =>
                        {
                            InventoryReleases.Enqueue(consume.Message);
                            return Task.CompletedTask;
                        }));
                    bus.ConfigureEndpoints(context);
                });
            });
            return builder.Build();
        }

        /// <summary>
        /// Доводит тестовую сагу до подтверждённой авторизации и команды выделения товаров.
        /// </summary>
        /// <param name="orderId">Идентификатор заказа.</param>
        /// <param name="productId">Идентификатор товара.</param>
        /// <param name="authorizationId">Идентификатор авторизации PSP.</param>
        /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
        public async Task StartAndAuthorizeAsync(Guid orderId, Guid productId, Guid authorizationId)
        {
            await Bus.Publish(new StartOrderSaga(orderId, [new(productId, 1, 100)], "test-token"));
            await WaitInventoryCommandAsync(orderId, OrderSagaCommandKind.ReserveInventory);
            await Bus.Publish(new OrderInventoryReserved(orderId, [productId]));
            await WaitCommandAsync(orderId, OrderSagaCommandKind.AuthorizePayment);
            await Bus.Publish(new OrderPaymentAuthorized(orderId, authorizationId));
            await WaitInventoryCommandAsync(orderId, OrderSagaCommandKind.AllocateInventory);
        }

        /// <summary>
        /// Читает сохранённое состояние тестовой саги без отслеживания изменений.
        /// </summary>
        /// <param name="id">Идентификатор записи.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — сохранённая сага либо <c>null</c>, если она ещё не создана.</returns>
        public async Task<OrderSagaState?> StateAsync(Guid id)
        {
            await using var scope = Host.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<OrderSagaDbContext>().Orders.AsNoTracking()
                .SingleOrDefaultAsync(state => state.CorrelationId == id);
        }

        /// <summary>
        /// Ожидает сохранения указанного состояния саги в пределах тестового таймаута.
        /// </summary>
        /// <param name="id">Идентификатор записи.</param>
        /// <param name="state">Ожидаемое имя состояния саги.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — состояние саги после достижения ожидаемого этапа.</returns>
        public async Task<OrderSagaState> WaitStateAsync(Guid id, string state)
        {
            await WaitAsync(async () => (await StateAsync(id))?.CurrentState == state);
            return (await StateAsync(id))!;
        }

        /// <summary>
        /// Ожидает получения команды нужного вида тестовым участником.
        /// </summary>
        /// <param name="id">Идентификатор записи.</param>
        /// <param name="kind">Ожидаемая операция участника саги.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — первая полученная команда указанного вида и заказа.</returns>
        public async Task<OrderSagaCommand> WaitCommandAsync(Guid id, OrderSagaCommandKind kind)
        {
            await WaitAsync(() => Task.FromResult(Commands.Any(command => command.CorrelationId == id && command.Kind == kind)));
            return Commands.First(command => command.CorrelationId == id && command.Kind == kind);
        }

        /// <summary>
        /// Ожидает публикации складской команды нужного заказа.
        /// </summary>
        /// <param name="id">Идентификатор заказа.</param>
        /// <param name="kind">Ожидаемая складская операция.</param>
        /// <returns>Задача <see cref="Task"/>, завершающаяся при получении команды.</returns>
        public async Task WaitInventoryCommandAsync(Guid id, OrderSagaCommandKind kind)
        {
            await WaitAsync(() => Task.FromResult(InventoryCommands.Any(
                command => command.CorrelationId == id && command.Kind == kind)));
        }

        /// <summary>
        /// Ожидает выполнения условия, ограничивая длительность тестового сценария.
        /// </summary>
        /// <param name="condition">Условие завершения асинхронного ожидания в тесте.</param>
        /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
        public async Task WaitAsync(Func<Task<bool>> condition)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!await condition()) await Task.Delay(50, timeout.Token);
        }

        /// <summary>
        /// Останавливает тестовый хост и освобождает принадлежащие ему контейнеры.
        /// </summary>
        /// <returns>Задача <see cref="ValueTask"/>, которая завершается после выполнения операции.</returns>
        public async ValueTask DisposeAsync()
        {
            if (Host is not null)
            {
                if (hostStarted) await Host.StopAsync();
                Host.Dispose();
            }
            if (inventoryHost is not null)
            {
                await inventoryHost.StopAsync();
                inventoryHost.Dispose();
            }

            await rabbit.DisposeAsync();
            await postgres.DisposeAsync();
        }
    }
}
