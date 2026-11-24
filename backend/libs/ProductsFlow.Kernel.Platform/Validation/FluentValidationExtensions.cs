using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Kernel.Platform.Validation;

/// <summary>
/// Расширения <see cref="FluentValidation"/> для интеграции с доменными Value Objects (<see cref="Result{T, E}"/>)
/// и <see cref="DomainError"/> без дублирования бизнес-инвариантов и без сериализации ошибок в строки.
/// </summary>
public static class FluentValidationExtensions
{
    /// <summary>
    /// Делегирует проверку свойства фабрике доменного Value Object (<c>Create(...)</c>),
    /// сохраняя исходный <see cref="DomainError"/> напрямую в <see cref="ValidationFailure.CustomState"/>.
    /// </summary>
    /// <typeparam name="T">Тип проверяемой команды или запроса.</typeparam>
    /// <typeparam name="TElement">Тип входного свойства.</typeparam>
    /// <typeparam name="TValueObject">Тип доменного объекта-значения.</typeparam>
    /// <param name="ruleBuilder">Построитель правила FluentValidation.</param>
    /// <param name="factoryMethod">Доменная фабрика создания Value Object.</param>
    /// <returns>Построитель правила для дальнейшей композиции.</returns>
    public static IRuleBuilderOptionsConditions<T, TElement> MustBeValueObject<T, TElement, TValueObject>(
        this IRuleBuilder<T, TElement> ruleBuilder,
        Func<TElement, Result<TValueObject, DomainError>> factoryMethod)
    {
        ArgumentNullException.ThrowIfNull(ruleBuilder);
        ArgumentNullException.ThrowIfNull(factoryMethod);

        return ruleBuilder.Custom((value, context) =>
        {
            var result = factoryMethod(value);
            if (result.IsSuccess)
            {
                return;
            }

            var error = result.Error;
            context.AddFailure(new ValidationFailure(context.PropertyPath, error.Description)
            {
                ErrorCode = error.Code,
                CustomState = error
            });
        });
    }

    /// <summary>
    /// Привязывает конкретный <see cref="DomainError"/> (код, описание, категорию и поле) к правилу FluentValidation
    /// через <see cref="ValidationFailure.CustomState"/> без промежуточной строковой сериализации.
    /// </summary>
    /// <typeparam name="T">Тип проверяемой команды или запроса.</typeparam>
    /// <typeparam name="TProperty">Тип проверяемого свойства.</typeparam>
    /// <param name="rule">Правило валидации.</param>
    /// <param name="error">Доменная или прикладная ошибка, возвращаемая при нарушении правила.</param>
    /// <returns>То же правило с привязанным <see cref="DomainError"/>.</returns>
    public static IRuleBuilderOptions<T, TProperty> WithDomainError<T, TProperty>(
        this IRuleBuilderOptions<T, TProperty> rule,
        DomainError error)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(error);

        return rule
            .WithErrorCode(error.Code)
            .WithMessage(error.Description)
            .WithState(_ => error);
    }
}
