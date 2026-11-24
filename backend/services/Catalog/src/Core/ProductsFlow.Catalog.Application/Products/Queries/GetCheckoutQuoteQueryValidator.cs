using FluentValidation;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Catalog.Application.Products.Queries;

/// <summary>
/// Валидатор FluentValidation для <see cref="GetCheckoutQuoteQuery"/>: проверяет положительность количества до обращения к БД.
/// </summary>
public sealed class GetCheckoutQuoteQueryValidator : AbstractValidator<GetCheckoutQuoteQuery>
{
    /// <summary>
    /// Инициализирует правило проверки количества товара для котировки.
    /// </summary>
    public GetCheckoutQuoteQueryValidator()
    {
        RuleFor(query => query.Quantity)
            .GreaterThan(0)
            .WithDomainError(ProductErrors.InvalidQuantity());
    }
}
