using FluentValidation;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Catalog.Application.Products.Commands;

/// <summary>
/// Валидатор FluentValidation для <see cref="UpdateProductCommand"/>.
/// Проверяет только переданные (не-<c>null</c>) поля через фабрики доменных Value Objects (<c>MustBeValueObject</c>)
/// без дублирования инвариантов.
/// </summary>
public sealed class UpdateProductCommandValidator : AbstractValidator<UpdateProductCommand>
{
    /// <summary>
    /// Инициализирует условные правила частичного обновления товара.
    /// </summary>
    public UpdateProductCommandValidator()
    {
        When(command => command.Name is not null, () =>
            RuleFor(command => command.Name!).MustBeValueObject(ProductName.Create));

        When(command => command.Category is not null, () =>
            RuleFor(command => command.Category!).MustBeValueObject(ProductCategory.Create));

        When(command => command.Price.HasValue, () =>
            RuleFor(command => command.Price!.Value).MustBeValueObject(ProductPrice.Create));
    }
}
