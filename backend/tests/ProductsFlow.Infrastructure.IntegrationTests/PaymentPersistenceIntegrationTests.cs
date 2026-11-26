using Npgsql;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Payment.Domain.UnitOfWork;
using ProductsFlow.Payment.Domain.Repositories;
using Payment.Persistence.Postgres;
using ProductsFlow.Payment.Domain.Aggregates;
using ProductsFlow.Payment.Domain.ValueObjects;
using Payment.Persistence.Postgres.Transactions;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверки доменных правил и контрактов: PaymentPersistenceIntegration.
/// </summary>
public class PaymentPersistenceIntegrationTests
{
    private static readonly DateTimeOffset OccurredAtUtc = new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Проверяет изоляцию DI-областей и откат незафиксированных авторизаций.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task DependencyInjectionIsolatesTransactionsAndRollsBackUncommittedPaymentsAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        var schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Migrations", "Payment", "001_initial.sql"));
        await using (var command = source.CreateCommand(schema)) await command.ExecuteNonQueryAsync();
        var services = new ServiceCollection();
        services.AddPaymentInfrastructure(postgres.GetConnectionString());
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        var factory = provider.GetRequiredService<IPaymentUnitOfWorkFactory>();
        var payment = PaymentAuthorization.Create("di-key", 100, "success", PspAuthorizeOutcome.Success, OccurredAtUtc).Value;
        IPaymentAuthorizationRepository abandonedRepository;
        await using (var abandoned = await factory.BeginAsync())
        {
            abandonedRepository = abandoned.Payments;
            Assert.True(await abandoned.Payments.AddAsync(payment));
        }
        await using (var unit = await factory.BeginAsync())
        {
            Assert.NotSame(abandonedRepository, unit.Payments);
            Assert.Null(await unit.Payments.GetByIdAsync(payment.Id));
            Assert.True(await unit.Payments.AddAsync(payment));
            await unit.CommitAsync();
        }
        await using (var unit = await factory.BeginAsync())
        {
            Assert.Equal(payment.Id, (await unit.Payments.GetByIdempotencyKeyAsync("di-key"))?.Id);
        }
        await using var scope = provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IPaymentAuthorizationRepository>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddAsync(payment));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await repository.GetByIdAsync(payment.Id));
    }

    /// <summary>
    /// Проверяет сохранение ключей и сверку неизвестного списания между транзакциями.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task AuthorizationPreservesIdempotencyAndUnknownCaptureAcrossTransactionsAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        var migration = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Migrations", "Payment", "001_initial.sql"));
        await using (var setup = source.CreateCommand(migration)) await setup.ExecuteNonQueryAsync();
        var payment = PaymentAuthorization.Create("auth-key", 300, "success", PspAuthorizeOutcome.Success, OccurredAtUtc).Value;
        await using (var unit = await PostgresPaymentUnitOfWork.BeginAsync(source))
        {
            Assert.True(await unit.Payments.AddAsync(payment));
        }
        await using (var unit = await PostgresPaymentUnitOfWork.BeginAsync(source))
        {
            Assert.Null(await unit.Payments.GetByIdAsync(payment.Id));
            Assert.True(await unit.Payments.AddAsync(payment));
            var duplicate = PaymentAuthorization.Create("auth-key", 300, "success", PspAuthorizeOutcome.Success, OccurredAtUtc).Value;
            Assert.False(await unit.Payments.AddAsync(duplicate));
            await unit.CommitAsync();
        }
        await using (var first = await PostgresPaymentUnitOfWork.BeginAsync(source))
        await using (var second = await PostgresPaymentUnitOfWork.BeginAsync(source))
        {
            var locked = await first.Payments.GetByIdAsync(payment.Id);
            Assert.NotNull(locked);
            Assert.True(locked.Capture("capture-key", PspCaptureOutcome.Unknown).IsSuccess);
            await first.Payments.SaveAsync(locked);
            var concurrent = second.Payments.GetByIdAsync(payment.Id);
            Assert.NotSame(concurrent, await Task.WhenAny(concurrent, Task.Delay(150)));
            await first.CommitAsync();
            var restored = await concurrent;
            Assert.NotNull(restored);
            Assert.Equal(PaymentAuthorizationStatus.CaptureUnknown, restored.Status);
            Assert.Equal("capture_pending_reconciliation", restored.Capture("other-key", PspCaptureOutcome.Captured).Error.Code);
            Assert.True(restored.ReconcileCapture("capture-key", PspCaptureLookupOutcome.NotFound).IsSuccess);
            await second.Payments.SaveAsync(restored);
            await second.CommitAsync();
        }
        await using (var unit = await PostgresPaymentUnitOfWork.BeginAsync(source))
        {
            var restored = await unit.Payments.GetByIdempotencyKeyAsync("capture-key");
            Assert.NotNull(restored);
            Assert.Equal(PaymentAuthorizationStatus.Authorized, restored.Status);
            Assert.True(restored.Capture("next-capture", PspCaptureOutcome.Captured).IsSuccess);
            await unit.Payments.SaveAsync(restored);
            await unit.CommitAsync();
        }
        await using (var unit = await PostgresPaymentUnitOfWork.BeginAsync(source))
        {
            var restored = await unit.Payments.GetByIdempotencyKeyAsync("next-capture");
            Assert.NotNull(restored);
            Assert.Equal(PaymentAuthorizationStatus.Captured, restored.Status);
        }
    }
}
