using System.Globalization;
using FluentValidation;

namespace ProductsFlow.Catalog.Api.Endpoints.Products.GetProductQuote;

/// <summary>
/// FluentValidation-валидатор синтаксиса query-параметра <c>quantity</c> в <see cref="GetProductQuoteRequest"/>.
/// Проверяет присутствие и целочисленный формат (<c>422</c>); доменное правило <c>quantity &gt; 0</c> проверяет <c>GetCheckoutQuoteQueryValidator</c>.
/// </summary>
internal sealed class GetProductQuoteRequestValidator : AbstractValidator<GetProductQuoteRequest>
{
    public GetProductQuoteRequestValidator()
    {
        RuleFor(request => request.Quantity)
            .Must(static raw =>
                !string.IsNullOrWhiteSpace(raw)
                && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            .OverridePropertyName("quantity")
            .WithMessage("Некорректный тип или формат значения");
    }
}
