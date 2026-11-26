using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Security.Identity.Abstractions;

namespace ProductsFlow.Inventory.Host.Api.Authentication;

/// <summary>
/// Контракт разрешения доверенного инициатора (<see cref="Actor"/> с актуальной ролью) по Bearer-токену.
/// </summary>
public interface IInventoryActorResolver
{
    /// <summary>
    /// Проверяет токен и возвращает подтверждённого <see cref="Actor"/>.
    /// </summary>
    /// <param name="token">Bearer access-токен.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Подтверждённый <see cref="Actor"/> либо ошибка авторизации.</returns>
    Task<Result<Actor, DomainError>> ResolveAsync(string token, CancellationToken cancellationToken = default);
}

/// <summary>
/// Реализация <see cref="IInventoryActorResolver"/> поверх <see cref="IAccessTokenVerifier"/>:
/// роль не извлекается из недоверенных claims токена (по умолчанию <see cref="ActorRole.User"/>).
/// </summary>
/// <param name="verifier">Верификатор JWT по публичным ключам Keycloak / Identity.</param>
public sealed class AccessTokenInventoryActorResolver(IAccessTokenVerifier verifier) : IInventoryActorResolver
{
    /// <inheritdoc />
    public async Task<Result<Actor, DomainError>> ResolveAsync(string token, CancellationToken cancellationToken = default)
    {
        var verified = await verifier.VerifyAsync(token, cancellationToken);
        return verified.IsFailure
            ? Result.Failure<Actor, DomainError>(verified.Error)
            : Result.Success<Actor, DomainError>(new Actor(verified.Value, ActorRole.User));
    }
}

/// <summary>
/// Фича <see cref="HttpContext.Features"/> с уже проверенным инициатором запроса (0 <c>IHttpContextAccessor</c> / 0 <c>AsyncLocal</c>).
/// </summary>
public interface IInventoryActorFeature
{
    /// <summary>Подтверждённый инициатор запроса.</summary>
    Actor Actor { get; }

    /// <summary>Исходный Bearer-токен (для возможной делегации во внутренние вызовы).</summary>
    string BearerToken { get; }
}

/// <summary>
/// Реализация <see cref="IInventoryActorFeature"/>, записываемая один раз в <see cref="InventoryBearerHandler"/>.
/// </summary>
/// <param name="Actor">Подтверждённый инициатор.</param>
/// <param name="BearerToken">Исходный Bearer-токен.</param>
public sealed record InventoryActorFeature(Actor Actor, string BearerToken) : IInventoryActorFeature;

/// <summary>
/// Zero-alloc параметр Minimal API (<c>readonly record struct</c> + <c>BindAsync</c>), извлекающий <see cref="Actor"/>
/// напрямую из <see cref="HttpContext.Features"/> за O(1) без <c>IHttpContextAccessor</c>.
/// </summary>
/// <param name="Actor">Подтверждённый инициатор запроса.</param>
/// <param name="BearerToken">Исходный Bearer-токен.</param>
public readonly record struct AuthenticatedInventoryActor(Actor Actor, string BearerToken)
{
    /// <summary>
    /// Привязывает проверенного инициатора из <see cref="HttpContext.Features"/>.
    /// </summary>
    /// <param name="context">Текущий контекст HTTP-запроса.</param>
    /// <returns>Значимый <see cref="AuthenticatedInventoryActor"/>.</returns>
    /// <exception cref="InvalidOperationException">Эндпоинт вызван без аутентификации <see cref="InventoryBearerHandler"/>.</exception>
    public static ValueTask<AuthenticatedInventoryActor> BindAsync(HttpContext context)
    {
        var feature = context.Features.Get<IInventoryActorFeature>()
            ?? throw new InvalidOperationException("AuthenticatedInventoryActor requires authenticated Bearer request.");

        return ValueTask.FromResult(new AuthenticatedInventoryActor(feature.Actor, feature.BearerToken));
    }
}
