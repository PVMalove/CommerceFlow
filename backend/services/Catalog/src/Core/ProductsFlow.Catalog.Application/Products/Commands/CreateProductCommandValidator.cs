using FluentValidation;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Catalog.Application.Products.Commands;

/// <summary>
/// Валидатор FluentValidation для <see cref="CreateProductCommand"/>.
/// Делегирует проверку доменных инвариантов напрямую фабрикам Value Objects (<c>MustBeValueObject</c>) —
/// нулевое дублирование правил длины/цены и отсечение невалидных команд до обращения к БД и Identity.
/// </summary>
public sealed class CreateProductCommandValidator : AbstractValidator<CreateProductCommand>
{
    /// <summary>
    /// Инициализирует декларативные правила валидации создания товара (компилируется один раз при старте в Singleton).
    /// </summary>
    public CreateProductCommandValidator()
    {
        RuleFor(command => command.Name).MustBeValueObject(ProductName.Create);
        RuleFor(command => command.Category).MustBeValueObject(ProductCategory.Create);
        RuleFor(command => command.Price).MustBeValueObject(ProductPrice.Create);
        RuleFor(command => command.Description)
            .NotNull()
            .WithDomainError(ProductErrors.InvalidProduct());
    }
}
