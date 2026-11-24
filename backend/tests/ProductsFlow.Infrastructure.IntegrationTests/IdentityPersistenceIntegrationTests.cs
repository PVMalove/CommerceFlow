using Npgsql;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Identity.Infrastructure.Transactions;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверки доменных правил и контрактов: IdentityPersistenceIntegration.
/// </summary>
public class IdentityPersistenceIntegrationTests
{
    /// <summary>
    /// Проверяет общую фиксацию пользователя, аудита, outbox и освобождение email при удалении.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task UserAuditAndOutboxCommitTogetherAndDeletionReleasesEmailAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        var migration = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Migrations", "Identity", "001_initial.sql"));
        await using (var setup = source.CreateCommand(migration)) await setup.ExecuteNonQueryAsync();
        var email = Email.Create("person@example.test").Value;
        var abandoned = User.Register(email, "hash-one");
        await using (var unit = await PostgresIdentityUnitOfWork.BeginAsync(source))
        {
            await unit.Users.AddAsync(abandoned);
        }
        await using (var check = await PostgresIdentityUnitOfWork.BeginAsync(source))
        {
            Assert.False(await check.Users.ExistsByEmailAsync(email));
        }

        await using var listener = await source.OpenConnectionAsync();
        await using (var listen = new NpgsqlCommand("LISTEN outbox_messages_inserted", listener)) await listen.ExecuteNonQueryAsync();
        var notified = false;
        listener.Notification += (_, _) => notified = true;
        var original = User.Register(email, "hash-two");
        await using (var unit = await PostgresIdentityUnitOfWork.BeginAsync(source))
        {
            await unit.Users.AddAsync(original);
            await unit.CommitAsync();
        }
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            while (!notified) await listener.WaitAsync(deadline.Token);
        }
        await using (var unit = await PostgresIdentityUnitOfWork.BeginAsync(source))
        {
            var stored = await unit.Users.GetByEmailAsync(email);
            Assert.NotNull(stored);
            Assert.Equal(original.Id, stored.Id);
            Assert.True(stored.Delete().IsSuccess);
            await unit.Users.SaveAsync(stored);
            await unit.CommitAsync();
        }
        await using (var unit = await PostgresIdentityUnitOfWork.BeginAsync(source))
        {
            Assert.False(await unit.Users.ExistsByEmailAsync(email));
            var tombstone = await unit.Users.GetByIdAsync(original.Id);
            Assert.NotNull(tombstone);
            Assert.True(tombstone.IsDeleted);
            Assert.Equal("!deleted-account!", tombstone.PasswordHash);
            await unit.Users.AddAsync(User.Register(email, "hash-three"));
            await unit.CommitAsync();
        }
        await using var verify = source.CreateCommand("SELECT (SELECT count(*) FROM users), (SELECT count(*) FROM user_audit_logs WHERE action = 'deleted'), (SELECT count(*) FROM user_audit_logs WHERE action IN ('deactivated', 'password_changed')), (SELECT count(*) FROM outbox_messages)");
        await using var reader = await verify.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2L, reader.GetInt64(0));
        Assert.Equal(1L, reader.GetInt64(1));
        Assert.Equal(0L, reader.GetInt64(2));
        Assert.Equal(3L, reader.GetInt64(3));
    }
}
