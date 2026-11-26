using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.Specifications;
using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Application.Authorization;

/// <summary>
/// Проверяет права владельца и актуальные полномочия администратора через Identity.
/// Должен вызываться строго ВНЕ открытой транзакции БД, чтобы сетевой вызов не удерживал соединение из пула.
/// </summary>
/// <param name="identity">Источник полномочий субъекта токена.</param>
public sealed class ProductAuthorizer(IIdentityGateway identity)
{
    private const string AdminRoleWireName = "admin";

    /// <summary>
    /// Возвращает состояние Identity, проверяя совпадение субъекта токена с вызывающим.
    /// </summary>
    /// <param name="actor">Подтверждённый вызывающий и его токен.</param>
    /// <param name="cancellationToken">Токен отмены внешнего запроса.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит состояние пользователя либо ожидаемый отказ.</returns>
    public async Task<Result<IdentityUser, DomainError>> FetchCurrentUserAsync(
        CatalogActor actor,
        CancellationToken cancellationToken = default)
    {
        var user = await identity.FetchCurrentUserAsync(actor.Token, cancellationToken);
        if (user.IsFailure)
        {
            return user;
        }

        return user.Value.Id == actor.Id
            ? user
            : Result.Failure<IdentityUser, DomainError>(CatalogApplicationErrors.ProductAccessDenied());
    }

    /// <summary>
    /// Проверяет актуальную роль администратора и активность учётной записи.
    /// </summary>
    /// <param name="actor">Подтверждённый вызывающий.</param>
    /// <param name="cancellationToken">Токен отмены обращения к Identity.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой равен <c>true</c> только для активного администратора либо содержит ошибку Identity.</returns>
    public async Task<Result<bool, DomainError>> IsAdminAsync(
        CatalogActor actor,
        CancellationToken cancellationToken = default)
    {
        var user = await FetchCurrentUserAsync(actor, cancellationToken);
        return user.Map(static value =>
            value.IsActive && string.Equals(value.Role, AdminRoleWireName, StringComparison.Ordinal));
    }

    /// <summary>
    /// Разрешает владельцу изменять товар без запроса Identity; для остальных требует активного администратора.
    /// </summary>
    /// <param name="actor">Подтверждённый вызывающий.</param>
    /// <param name="product">Товар с неизменяемым идентификатором владельца.</param>
    /// <param name="cancellationToken">Токен отмены проверки полномочий.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой подтверждает доступ либо содержит отказ.</returns>
    public Task<UnitResult<DomainError>> RequireOwnerOrAdminAsync(
        CatalogActor actor,
        Product product,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(product);
        return RequireOwnerOrAdminAsync(actor, product.OwnerId, cancellationToken);
    }

    /// <summary>
    /// Разрешает владельцу доступ по <see cref="OwnerId"/> без сетевого вызова (используется после закрытия read-транзакции).
    /// </summary>
    /// <param name="actor">Подтверждённый вызывающий.</param>
    /// <param name="ownerId">Строго типизированный идентификатор владельца товара.</param>
    /// <param name="cancellationToken">Токен отмены проверки полномочий.</param>
    /// <returns>Успех либо отказ доступа / недоступности Identity.</returns>
    public async Task<UnitResult<DomainError>> RequireOwnerOrAdminAsync(
        CatalogActor actor,
        OwnerId ownerId,
        CancellationToken cancellationToken = default)
    {
        if (actor.Id == ownerId.Value)
        {
            return UnitResult.Success<DomainError>();
        }

        var admin = await IsAdminAsync(actor, cancellationToken);
        if (admin.IsFailure)
        {
            return UnitResult.Failure(admin.Error);
        }

        return admin.Value
            ? UnitResult.Success<DomainError>()
            : UnitResult.Failure(CatalogApplicationErrors.ProductAccessDenied());
    }

    /// <summary>Добирает состояние неизвестного инициатора и проверяет доступ администратора до write-транзакции.</summary>
    /// <param name="actor">Инициатор записи.</param>
    /// <param name="targetOwnerId">Владелец ресурса.</param>
    /// <param name="current">Текущий локальный снимок.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Снимок для гидратации либо отказ. Известный статус проверяется под блокировкой.</returns>
    public async Task<Result<IdentityUser?, DomainError>> HydrateWriterAsync(
        CatalogActor actor, Guid targetOwnerId, OwnerSnapshot? current, CancellationToken cancellationToken = default)
    {
        if (current is { IsComplete: true, IsActive: false })
        {
            return Result.Failure<IdentityUser?, DomainError>(CatalogApplicationErrors.ProductAccessDenied());
        }

        if (actor.Id == targetOwnerId && current is { IsComplete: true })
        {
            return Result.Success<IdentityUser?, DomainError>(null);
        }

        var hydrated = await FetchCurrentUserAsync(actor, cancellationToken);
        if (hydrated.IsFailure)
        {
            return Result.Failure<IdentityUser?, DomainError>(hydrated.Error);
        }

        if (!hydrated.Value.IsActive || (actor.Id != targetOwnerId
                                         && !string.Equals(hydrated.Value.Role, AdminRoleWireName,
                                             StringComparison.Ordinal)))
        {
            return Result.Failure<IdentityUser?, DomainError>(CatalogApplicationErrors.ProductAccessDenied());
        }

        return Result.Success<IdentityUser?, DomainError>(current is { IsComplete: true } ? null : hydrated.Value);
    }

    /// <summary>Проверяет инициатора под той же блокировкой, которую использует обновление владельца.</summary>
    /// <param name="owners">Проекция в текущей write-транзакции.</param>
    /// <param name="actor">Инициатор записи.</param>
    /// <param name="targetOwnerId">Владелец ресурса.</param>
    /// <param name="hydrated">Состояние, полученное до транзакции.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Результат проверки активности и роли.</returns>
    public async Task<UnitResult<DomainError>> RequireActiveWriterAsync(
        IOwnerReadModel owners, CatalogActor actor, Guid targetOwnerId, IdentityUser? hydrated,
        CancellationToken cancellationToken = default)
    {
        if (hydrated is not null)
        {
            await owners.ApplyAsync(actor.Id, hydrated.Role, hydrated.IsActive, 0, cancellationToken);
        }

        var current = await owners.LockForWriteAsync(actor.Id, cancellationToken);
        return current is { IsComplete: true, IsActive: true }
               && (actor.Id == targetOwnerId ||
                   string.Equals(current.Role, AdminRoleWireName, StringComparison.Ordinal))
            ? UnitResult.Success<DomainError>()
            : UnitResult.Failure(CatalogApplicationErrors.ProductAccessDenied());
    }
}
