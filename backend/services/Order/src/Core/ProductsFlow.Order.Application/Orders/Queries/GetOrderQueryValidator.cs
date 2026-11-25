using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;
using ProductsFlow.Order.Application.Errors;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Orders.Queries;

/// <summary>
/// Синхронный валидатор запроса <see cref="GetOrderQuery"/>.
/// </summary>
public sealed class GetOrderQueryValidator : AbstractValidator<GetOrderQuery>
{
    /// <summary>
    /// Инициализирует правила проверки субъекта запроса и <see cref="OrderId"/>.
    /// </summary>
    public GetOrderQueryValidator()
    {
        RuleFor(query => query.Actor)
            .Must(actor => actor is not null && actor.Id != Guid.Empty)
            .WithDomainError(OrderApplicationErrors.InvalidActor());

        RuleFor(query => query.OrderId).MustBeValueObject(OrderId.Create);
    }
}
