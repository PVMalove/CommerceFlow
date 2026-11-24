using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Products.Commands;

/// <summary>
/// Создаёт товар через доменную фабрику <see cref="Product.Create(Guid, string, string?, decimal, string, Guid, DateTimeOffset)"/>
/// и при холодном промахе запрашивает Identity строго ВНЕ открытой транзакции БД, затем атомарно фиксирует владельца и товар.
/// </summary>
/// <param name="transactions">Фабрика изолированных транзакций Catalog.</param>
/// <param name="authorizer">Проверка субъекта токена и полномочий.</param>
/// <param name="mapper">Преобразование агрегата в прикладной ответ.</param>
/// <param name="clock">Часы операции для явной передачи времени в доменную модель.</param>
public sealed class CreateProductCommandHandler(
    ICatalogUnitOfWorkFactory transactions,
    ProductAuthorizer authorizer,
    ProductViewMapper mapper,
    TimeProvider clock) : ICommandHandler<CreateProductCommand, ProductView>
{
    /// <inheritdoc />
    public async Task<Result<ProductView, DomainError>> Handle(
        CreateProductCommand command,
        CancellationToken cancellationToken)
    {
        bool needsColdHydration;
        await using (var readUnit = await transactions.BeginAsync(cancellationToken: cancellationToken))
        {
            var owner = await readUnit.Owners.GetAsync(command.Actor.Id, cancellationToken);
            needsColdHydration = owner is null || !owner.IsComplete;
        }

        IdentityUser? hydratedOwner = null;
        if (needsColdHydration)
        {
            var identity = await authorizer.FetchCurrentUserAsync(command.Actor, cancellationToken);
            if (identity.IsFailure)
            {
                return Result.Failure<ProductView, DomainError>(identity.Error);
            }

            hydratedOwner = identity.Value;
        }

        await using var unit = await transactions.BeginAsync(
            actorUserId: command.Actor.Id,
            cancellationToken: cancellationToken);

        if (hydratedOwner is not null)
        {
            await unit.Owners.ApplyAsync(
                hydratedOwner.Id,
                hydratedOwner.Role,
                hydratedOwner.IsActive,
                0,
                cancellationToken);
        }

        var created = Product.Create(
            Guid.NewGuid(),
            command.Name,
            command.Description,
            command.Price,
            command.Category,
            command.Actor.Id,
            clock.GetUtcNow());

        if (created.IsFailure)
        {
            return Result.Failure<ProductView, DomainError>(created.Error);
        }

        var added = await unit.Products.AddAsync(created.Value, cancellationToken);
        if (added.IsFailure)
        {
            return Result.Failure<ProductView, DomainError>(added.Error);
        }

        await unit.CommitAsync(cancellationToken);
        return Result.Success<ProductView, DomainError>(mapper.Map(created.Value));
    }
}
