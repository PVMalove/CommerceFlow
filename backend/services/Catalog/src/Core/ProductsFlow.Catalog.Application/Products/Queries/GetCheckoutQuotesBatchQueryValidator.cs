using FluentValidation;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Catalog.Application.Products.Queries;

/// <summary>
/// Валидатор FluentValidation для <see cref="GetCheckoutQuotesBatchQuery"/>:
/// проверяет непустой пакет (1..100) и положительность количества каждой позиции до обращения к БД.
/// </summary>
public sealed class GetCheckoutQuotesBatchQueryValidator : AbstractValidator<GetCheckoutQuotesBatchQuery>
{
    /// <summary>
    /// Инициализирует правила проверки пакетного запроса котировок.
    /// </summary>
    public GetCheckoutQuotesBatchQueryValidator()
    {
        RuleFor(query => query.Items)
            .NotEmpty()
            .Must(items => items.Count <= 100)
            .WithDomainError(ProductErrors.InvalidQuantity());

        RuleForEach(query => query.Items)
            .Must(item => item.Quantity > 0)
            .WithDomainError(ProductErrors.InvalidQuantity());
    }
}
