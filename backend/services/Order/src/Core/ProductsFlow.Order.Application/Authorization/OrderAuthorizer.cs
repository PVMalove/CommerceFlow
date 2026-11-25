using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Authorization;

/// <summary>
/// Прикладная политика авторизации операций микросервиса Order (владелец ресурса либо администратор).
/// </summary>
public sealed class OrderAuthorizer
{
    /// <summary>
    /// Проверяет, что субъект запроса валиден и является владельцем заказа либо администратором.
    /// </summary>
    /// <param name="actor">Аутентифицированный субъект запроса.</param>
    /// <param name="ownerId">Владелец запрашиваемого заказа.</param>
    /// <returns>Успех либо ошибка <c>invalid_actor</c> / <c>order_forbidden</c>.</returns>
    public UnitResult<DomainError> EnsureOwnerOrAdmin(Actor? actor, CustomerId ownerId)
    {
        if (actor is null || actor.Id == Guid.Empty)
        {
            return UnitResult.Failure(OrderApplicationErrors.InvalidActor());
        }

        if (actor.Role == ActorRole.Admin || actor.Id == ownerId.Value)
        {
            return UnitResult.Success<DomainError>();
        }

        return UnitResult.Failure(OrderApplicationErrors.OrderForbidden());
    }
}
