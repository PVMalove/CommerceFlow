using FluentValidation;
using ProductsFlow.Kernel.Platform.Validation;
using ProductsFlow.Order.Application.Errors;

namespace ProductsFlow.Order.Application.Cart.Queries;

/// <summary>
/// Синхронный валидатор запроса <see cref="GetCartQuery"/>.
/// </summary>
public sealed class GetCartQueryValidator : AbstractValidator<GetCartQuery>
{
    /// <summary>
    /// Инициализирует правило проверки аутентифицированного покупателя.
    /// </summary>
    public GetCartQueryValidator()
    {
        RuleFor(query => query.Actor)
            .Must(actor => actor is not null && actor.Id != Guid.Empty)
            .WithDomainError(OrderApplicationErrors.InvalidActor());
    }
}
