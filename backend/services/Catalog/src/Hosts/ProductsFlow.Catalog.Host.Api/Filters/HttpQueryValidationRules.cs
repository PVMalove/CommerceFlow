using System.Globalization;
using FluentValidation;

namespace ProductsFlow.Catalog.Api.Filters;

/// <summary>
/// Переиспользуемые FluentValidation-правила синтаксической проверки HTTP query-параметров без аллокаций.
/// </summary>
internal static class HttpQueryValidationRules
{
    internal static IRuleBuilderOptions<T, string?> MustBeValidOptionalLimit<T>(
        this IRuleBuilder<T, string?> ruleBuilder) =>
        ruleBuilder
            .Must(static raw =>
                raw is null
                || (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                    && value is >= 1 and <= 100))
            .WithMessage("Ожидается целое число от 1 до 100");

    internal static IRuleBuilderOptions<T, string?> MustBeValidOptionalPrice<T>(
        this IRuleBuilder<T, string?> ruleBuilder) =>
        ruleBuilder
            .Must(static raw =>
                raw is null
                || (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
                    && value >= 0m))
            .WithMessage("Ожидается конечная неотрицательная цена");

    internal static IRuleBuilderOptions<T, string?> MustBeValidOptionalBoolean<T>(
        this IRuleBuilder<T, string?> ruleBuilder) =>
        ruleBuilder
            .Must(static raw => raw is null || bool.TryParse(raw, out _))
            .WithMessage("Ожидается логическое значение true или false");
}
