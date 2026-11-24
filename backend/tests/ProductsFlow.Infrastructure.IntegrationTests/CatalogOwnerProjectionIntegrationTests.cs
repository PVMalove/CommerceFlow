using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.OwnerProjection;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Commands;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Infrastructure;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверяет атомарность inbox, раздельные версии полей и обновление прежней схемы Catalog.
/// </summary>
public class CatalogOwnerProjectionIntegrationTests
{
    /// <summary>
    /// Проверяет commit inbox, пропуск дубликата до разбора тела и rollback захвата при повреждённом payload.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после повторной успешной обработки того же номера.</returns>
    [Fact]
    public async Task InboxAndOwnerCommitTogetherAndMalformedPayloadDoesNotClaimMessageAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await ServicesAsync(postgres.GetConnectionString());
        var handler = services.GetRequiredService<ICommandHandler<ApplyIdentityEventCommand>>();
        var owner = Guid.NewGuid();
        var message = Event(1, "user.registered.v1", $"{{\"user_id\":\"{owner}\"}}");
        Assert.True((await handler.Handle(new(message), CancellationToken.None)).IsSuccess);
        Assert.True((await handler.Handle(new(Event(1, "user.registered.v1", "not-json")), CancellationToken.None)).IsSuccess);
        Assert.True((await handler.Handle(new(Event(2, "user.deactivated.v1", "{}")), CancellationToken.None)).IsFailure);
        await using (var verify = await services.GetRequiredService<ICatalogUnitOfWorkFactory>().BeginAsync())
        {
            Assert.True((await verify.Owners.GetAsync(owner))!.IsActive);
            var inbox = (await verify.IdentityEvents.GetAsync(1))!;
            using var trace = JsonDocument.Parse(inbox.TraceContext!);
            Assert.Equal(message.TraceContext["traceparent"], trace.RootElement.GetProperty("traceparent").GetString());
            Assert.Null(await verify.IdentityEvents.GetAsync(2));
        }

        Assert.True((await handler.Handle(new(Event(2, "user.deactivated.v1", $"{{\"user_id\":\"{owner}\"}}")), CancellationToken.None)).IsSuccess);
        await using var final = await services.GetRequiredService<ICatalogUnitOfWorkFactory>().BeginAsync();
        Assert.False((await final.Owners.GetAsync(owner))!.IsActive);
        Assert.NotNull(await final.IdentityEvents.GetAsync(2));
        Assert.True((await handler.Handle(new(Event(3, "user.password_changed.v1", $"{{\"user_id\":\"{owner}\",\"is_active\":true}}")), CancellationToken.None)).IsSuccess);
        Assert.NotNull(await final.IdentityEvents.GetAsync(3));
        Assert.False((await final.Owners.GetAsync(owner))!.IsActive);
    }

    /// <summary>
    /// Проверяет задержавшуюся активность после более новой роли и холодный добор только неизвестных полей.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки ролей и активности при переупорядочении событий.</returns>
    [Fact]
    public async Task PartialVersionsPreserveDelayedActivityAndColdHydrationCannotOverwriteNewerRoleAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await ServicesAsync(postgres.GetConnectionString());
        var handler = services.GetRequiredService<ICommandHandler<ApplyIdentityEventCommand>>();
        var create = services.GetRequiredService<ICommandHandler<CreateProductCommand, ProductView>>();
        var owner = Guid.NewGuid();
        Assert.True((await handler.Handle(new(Event(20, "user.role_changed.v1", $"{{\"user_id\":\"{owner}\",\"role\":\"admin\"}}")), CancellationToken.None)).IsSuccess);
        await using (var verify = await services.GetRequiredService<ICatalogUnitOfWorkFactory>().BeginAsync())
        {
            var unknown = (await verify.Owners.GetAsync(owner))!;
            Assert.False(unknown.IsActive);
            Assert.False(unknown.IsComplete);
        }

        services.GetRequiredService<CatalogIdentityStub>().Users["owner"] = new IdentityUser(owner, "user", true);
        Assert.True((await create.Handle(new(new CatalogActor(owner, "owner"), "Product", "", 1m, "Category"), CancellationToken.None)).IsSuccess);
        Assert.True((await handler.Handle(new(Event(10, "user.deactivated.v1", $"{{\"user_id\":\"{owner}\"}}")), CancellationToken.None)).IsSuccess);
        await using (var verify = await services.GetRequiredService<ICatalogUnitOfWorkFactory>().BeginAsync())
        {
            var projected = (await verify.Owners.GetAsync(owner))!;
            Assert.Equal("admin", projected.Role);
            Assert.False(projected.IsActive);
            Assert.True(projected.IsComplete);
            Assert.Equal(20, projected.LastAppliedOutboxId);
        }

        Assert.True((await handler.Handle(new(Event(15, "user.activated.v1", $"{{\"id\":\"{owner}\"}}")), CancellationToken.None)).IsSuccess);
        Assert.True((await handler.Handle(new(Event(18, "user.role_changed.v1", $"{{\"id\":\"{owner}\",\"new_role\":\"user\"}}")), CancellationToken.None)).IsSuccess);
        await using var final = await services.GetRequiredService<ICatalogUnitOfWorkFactory>().BeginAsync();
        var result = (await final.Owners.GetAsync(owner))!;
        Assert.True(result.IsActive);
        Assert.Equal("admin", result.Role);
        Assert.Equal(20, result.LastAppliedOutboxId);
        Assert.NotNull(await final.IdentityEvents.GetAsync(18));
    }

    /// <summary>
    /// Проверяет сохранность старой проекции при EF-миграции и корректное обновление разных полей после неё.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки обновлённой схемы.</returns>
    [Fact]
    public async Task MigrationPreservesExistingProjectionWithoutRawSqlAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        var owner = Guid.NewGuid();
        await using (var database = Context(connectionString))
        {
            var first = database.Database.GetMigrations().Single(name => name.EndsWith("InitialCatalog", StringComparison.Ordinal));
            await database.GetService<IMigrator>().MigrateAsync(first);
        }

        await using (var legacy = new LegacyCatalogOwnersContext(new DbContextOptionsBuilder<LegacyCatalogOwnersContext>().UseNpgsql(connectionString).Options))
        {
            legacy.Owners.Add(new LegacyCatalogOwner(owner, "user", true, 50));
            await legacy.SaveChangesAsync();
        }

        await using var services = await ServicesAsync(connectionString);
        await using var unit = await services.GetRequiredService<ICatalogUnitOfWorkFactory>().BeginAsync();
        Assert.True((await unit.Owners.GetAsync(owner))!.IsComplete);
        Assert.True(await unit.Owners.ApplyAsync(owner, null, false, 60));
        Assert.True(await unit.Owners.ApplyAsync(owner, "admin", null, 55));
        Assert.False(await unit.Owners.ApplyAsync(owner, null, true, 59));
        var snapshot = (await unit.Owners.GetAsync(owner))!;
        Assert.Equal("admin", snapshot.Role);
        Assert.False(snapshot.IsActive);
        Assert.Equal(60, snapshot.LastAppliedOutboxId);
        await unit.CommitAsync();
    }

    private static async Task<ServiceProvider> ServicesAsync(string connectionString)
    {
        await using var database = Context(connectionString);
        await database.Database.MigrateAsync();
        return new ServiceCollection().AddSingleton<CatalogIdentityStub>()
            .AddSingleton<IIdentityGateway>(provider => provider.GetRequiredService<CatalogIdentityStub>())
            .AddCatalogApplication().AddCatalogInfrastructure(connectionString)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static CatalogDbContext Context(string connectionString)
    {
        return new CatalogDbContext(new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql(connectionString).Options);
    }

    private static IncomingEvent Event(long id, string type, string body)
    {
        return new IncomingEvent(
            Encoding.UTF8.GetBytes(body),
            id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            type,
            type,
            new Dictionary<string, string> { ["traceparent"] = "00-11111111111111111111111111111111-1111111111111111-01" });
    }
}
