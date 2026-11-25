using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Order.Application.Decorators;

/// <summary>
/// Декоратор синхронной валидации <see cref="FluentValidation"/> для <see cref="ICommandHandler{TCommand}"/>.
/// </summary>
/// <typeparam name="TCommand">Тип команды без возвращаемого тела.</typeparam>
/// <param name="inner">Декорируемый обработчик команды.</param>
/// <param name="validators">Зарегистрированные валидаторы для данной команды.</param>
public sealed class ValidationUnitCommandHandlerDecorator<TCommand>(
    ICommandHandler<TCommand> inner,
    IEnumerable<IValidator<TCommand>> validators)
    : ICommandHandler<TCommand>
    where TCommand : ICommand
{
    private readonly IValidator<TCommand>[] validatorsArray =
        validators as IValidator<TCommand>[] ?? validators.ToArray();

    /// <inheritdoc />
    public Task<UnitResult<DomainError>> Handle(TCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (validatorsArray.Length == 0)
        {
            return inner.Handle(command, cancellationToken);
        }

        List<ValidationFailure>? failures = null;
        for (var index = 0; index < validatorsArray.Length; index++)
        {
            var validation = validatorsArray[index].Validate(command);
            if (!validation.IsValid)
            {
                (failures ??= new List<ValidationFailure>(validation.Errors.Count)).AddRange(validation.Errors);
            }
        }

        if (failures is not null)
        {
            return Task.FromResult(UnitResult.Failure(
                FluentValidationResultMapper.ToDomainError(failures)));
        }

        return inner.Handle(command, cancellationToken);
    }
}
