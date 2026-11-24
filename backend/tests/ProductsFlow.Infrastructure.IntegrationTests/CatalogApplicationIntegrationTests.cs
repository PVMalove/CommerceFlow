using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Commands;
using ProductsFlow.Catalog.Application.Products.Queries;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Infrastructure;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверяет прикладные сценарии Catalog с настоящими транзакциями PostgreSQL, 3-слойным Scrutor-конвейером и подменой только Identity.
/// </summary>
public class CatalogApplicationIntegrationTests
{
    /// <summary>
    /// Проверяет атомарность холодного добора владельца, отсутствие повторного обращения к Identity и сохранение аудита.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки сохранённых изменений.</returns>
    [Fact]
    public async Task CreateRollsBackColdOwnerOnValidationFailureAndUsesCachedProjectionAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await ServicesAsync(postgres.GetConnectionString());
        var gateway = services.GetRequiredService<CatalogIdentityStub>();
        var actor = new CatalogActor(Guid.NewGuid(), "owner");
        gateway.Users[actor.Token] = new IdentityUser(actor.Id, "user", true);
        var handler = services.GetRequiredService<ICommandHandler<CreateProductCommand, ProductView>>();
        var failed = await handler.Handle(new(actor, "Product", "", -1m, "Category"), CancellationToken.None);
        Assert.Equal("invalid_price", failed.Error.Code);
        await using (var unit = await services.GetRequiredService<ICatalogUnitOfWorkFactory>().BeginAsync())
        {
            Assert.Null(await unit.Owners.GetAsync(actor.Id));
        }

        var created = (await handler.Handle(new(actor, "Product", "Details", 1.005m, "Category"), CancellationToken.None)).Value;
        Assert.Equal(actor.Id, created.UserId);
        Assert.Equal(1, gateway.Calls);
        gateway.Failure = CatalogApplicationErrors.IdentityUnavailable();
        Assert.True((await handler.Handle(new(actor, "Another product", "", 2m, "Category"), CancellationToken.None)).IsSuccess);
        Assert.Equal(1, gateway.Calls);
        await using var verify = await services.GetRequiredService<ICatalogUnitOfWorkFactory>().BeginAsync();
        Assert.Equal(0, (await verify.Owners.GetAsync(actor.Id))!.LastAppliedOutboxId);
        Assert.Equal(actor.Id, Assert.Single(await verify.Audit.GetByProductAsync(created.Id)).ActorUserId);
    }

    /// <summary>
    /// Проверяет изменения владельцем и администратором, запрет для постороннего и доступ к аудиту после удаления.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки полного жизненного цикла товара.</returns>
    [Fact]
    public async Task MutationsRequireOwnershipOrActiveAdminAndPreserveDeletedAuditAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await ServicesAsync(postgres.GetConnectionString());
        var gateway = services.GetRequiredService<CatalogIdentityStub>();
        var owner = new CatalogActor(Guid.NewGuid(), "owner");
        var stranger = new CatalogActor(Guid.NewGuid(), "stranger");
        var admin = new CatalogActor(Guid.NewGuid(), "admin");
        gateway.Users[owner.Token] = new(owner.Id, "user", true);
        gateway.Users[stranger.Token] = new(stranger.Id, "user", true);
        gateway.Users[admin.Token] = new(admin.Id, "admin", false);

        var create = services.GetRequiredService<ICommandHandler<CreateProductCommand, ProductView>>();
        var updates = services.GetRequiredService<ICommandHandler<UpdateProductCommand, ProductView>>();
        var deactivate = services.GetRequiredService<ICommandHandler<DeactivateProductCommand, ProductView>>();
        var activate = services.GetRequiredService<ICommandHandler<ActivateProductCommand, ProductView>>();
        var delete = services.GetRequiredService<ICommandHandler<DeleteProductCommand>>();
        var audit = services.GetRequiredService<IQueryHandler<GetProductAuditQuery, IReadOnlyList<ProductAuditEntry>>>();

        var product = (await create.Handle(new(owner, "Product", "", 1m, "Category"), CancellationToken.None)).Value;
        Assert.Equal("PRODUCT_ACCESS_DENIED", (await updates.Handle(new(product.Id, stranger, Price: 99m), CancellationToken.None)).Error.Code);
        Assert.True((await updates.Handle(new(product.Id, owner, Price: 2m), CancellationToken.None)).IsSuccess);
        var beforeOwnerChange = gateway.Calls;
        Assert.True((await deactivate.Handle(new(product.Id, owner), CancellationToken.None)).IsSuccess);
        Assert.Equal(beforeOwnerChange, gateway.Calls);
        Assert.Equal("already_deactivated", (await deactivate.Handle(new(product.Id, owner), CancellationToken.None)).Error.Code);
        Assert.Equal("PRODUCT_ACCESS_DENIED", (await activate.Handle(new(product.Id, admin), CancellationToken.None)).Error.Code);
        gateway.Users[admin.Token] = new(admin.Id, "admin", true);
        Assert.True((await activate.Handle(new(product.Id, admin), CancellationToken.None)).IsSuccess);
        var forgedSubject = new CatalogActor(stranger.Id, admin.Token);
        Assert.Equal("PRODUCT_ACCESS_DENIED", (await updates.Handle(new(product.Id, forgedSubject, Price: 99m), CancellationToken.None)).Error.Code);
        Assert.True((await delete.Handle(new(product.Id, owner), CancellationToken.None)).IsSuccess);
        Assert.Equal("PRODUCT_ACCESS_DENIED", (await audit.Handle(new(product.Id, owner), CancellationToken.None)).Error.Code);
        var entries = (await audit.Handle(new(product.Id, admin), CancellationToken.None)).Value;
        Assert.Equal(5, entries.Count);
        Assert.Equal("deleted", entries[0].Action);
        Assert.Equal("PRODUCT_NOT_FOUND", (await updates.Handle(new(product.Id, owner, Price: 10m), CancellationToken.None)).Error.Code);
    }

    /// <summary>
    /// Проверяет скрытие карточек и строгие ограничения checkout даже для владельца и активного администратора.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки видимости и цены в копейках.</returns>
    [Fact]
    public async Task CheckoutQuoteUsesAuthoritativePriceAndNeverBypassesEligibilityAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await ServicesAsync(postgres.GetConnectionString());
        var gateway = services.GetRequiredService<CatalogIdentityStub>();
        var owner = new CatalogActor(Guid.NewGuid(), "owner");
        var admin = new CatalogActor(Guid.NewGuid(), "admin");
        gateway.Users[owner.Token] = new(owner.Id, "user", true);
        gateway.Users[admin.Token] = new(admin.Id, "admin", true);

        var create = services.GetRequiredService<ICommandHandler<CreateProductCommand, ProductView>>();
        var get = services.GetRequiredService<IQueryHandler<GetProductQuery, ProductView>>();
        var quotes = services.GetRequiredService<IQueryHandler<GetCheckoutQuoteQuery, CheckoutQuoteView>>();
        var deactivate = services.GetRequiredService<ICommandHandler<DeactivateProductCommand, ProductView>>();

        var product = (await create.Handle(new(owner, "Product", "Details", 1.005m, "Category"), CancellationToken.None)).Value;
        Assert.True((await get.Handle(new(product.Id, null), CancellationToken.None)).IsSuccess);
        var calls = gateway.Calls;
        var quote = (await quotes.Handle(new(product.Id, 3, admin), CancellationToken.None)).Value;
        Assert.Equal(101, quote.UnitPriceKopecks);
        Assert.Equal(3, quote.Quantity);
        Assert.Equal("Details", quote.Description);
        Assert.Equal(0, quote.DiscountAmount);
        Assert.Equal("invalid_quantity", (await quotes.Handle(new(product.Id, 0, owner), CancellationToken.None)).Error.Code);
        Assert.Equal("CHECKOUT_QUOTE_PRODUCT_NOT_FOUND", (await quotes.Handle(new(Guid.NewGuid(), 1, owner), CancellationToken.None)).Error.Code);
        Assert.Equal(calls, gateway.Calls);
        await deactivate.Handle(new(product.Id, owner), CancellationToken.None);
        Assert.Equal("PRODUCT_NOT_FOUND", (await get.Handle(new(product.Id, null), CancellationToken.None)).Error.Code);
        Assert.True((await get.Handle(new(product.Id, owner), CancellationToken.None)).IsSuccess);
        Assert.True((await get.Handle(new(product.Id, admin), CancellationToken.None)).IsSuccess);
        Assert.Equal("CHECKOUT_QUOTE_PRODUCT_INACTIVE", (await quotes.Handle(new(product.Id, 1, owner), CancellationToken.None)).Error.Code);
        Assert.Equal("CHECKOUT_QUOTE_PRODUCT_INACTIVE", (await quotes.Handle(new(product.Id, 1, admin), CancellationToken.None)).Error.Code);
        await using (var unit = await services.GetRequiredService<ICatalogUnitOfWorkFactory>().BeginAsync())
        {
            await unit.Owners.ApplyAsync(owner.Id, null, false, 1);
            await unit.CommitAsync();
        }

        Assert.Equal("CHECKOUT_QUOTE_PRODUCT_HIDDEN", (await quotes.Handle(new(product.Id, 1, admin), CancellationToken.None)).Error.Code);
        gateway.Failure = CatalogApplicationErrors.IdentityUnavailable();
        Assert.Equal("CHECKOUT_QUOTE_PRODUCT_HIDDEN", (await quotes.Handle(new(product.Id, 1, owner), CancellationToken.None)).Error.Code);
    }

    /// <summary>
    /// Проверяет безопасный отказ при недоступности Identity и несовпадении субъекта токена с вызывающим.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки отказов без сохранения проекции.</returns>
    [Fact]
    public async Task IdentityFailuresAndMismatchedSubjectsDoNotCreateOwnersAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var services = await ServicesAsync(postgres.GetConnectionString());
        var gateway = services.GetRequiredService<CatalogIdentityStub>();
        var actor = new CatalogActor(Guid.NewGuid(), "token");
        var handler = services.GetRequiredService<ICommandHandler<CreateProductCommand, ProductView>>();
        gateway.Failure = CatalogApplicationErrors.IdentityUnavailable();
        Assert.Equal("IDENTITY_UNAVAILABLE", (await handler.Handle(new(actor, "Product", "", 1m, "Category"), CancellationToken.None)).Error.Code);
        gateway.Failure = null;
        gateway.Users[actor.Token] = new IdentityUser(Guid.NewGuid(), "admin", true);
        Assert.Equal("PRODUCT_ACCESS_DENIED", (await handler.Handle(new(actor, "Product", "", 1m, "Category"), CancellationToken.None)).Error.Code);
        await using var unit = await services.GetRequiredService<ICatalogUnitOfWorkFactory>().BeginAsync();
        Assert.Null(await unit.Owners.GetAsync(actor.Id));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            handler.Handle(new(actor, "Product", "", 1m, "Category"), cancelled.Token));
    }

    private static async Task<ServiceProvider> ServicesAsync(string connectionString)
    {
        await using var context = new CatalogDbContext(new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql(connectionString).Options);
        await context.Database.MigrateAsync();
        return new ServiceCollection().AddSingleton<CatalogIdentityStub>()
            .AddSingleton<IIdentityGateway>(provider => provider.GetRequiredService<CatalogIdentityStub>())
            .AddCatalogApplication().AddCatalogInfrastructure(connectionString)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }
}
