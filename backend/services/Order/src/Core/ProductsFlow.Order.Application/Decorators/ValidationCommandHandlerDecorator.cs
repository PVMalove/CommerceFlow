using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Order.Application.Decorators;

/// <summary>
/// Декоратор синхронной валидации <see cref="FluentValidation"/> для <see cref="ICommandHandler{TCommand, TResponse}"/>.
/// Выполняет <c>Singleton</c>-валидаторы до входа в обработчик без аллокации async state machine и списка ошибок на валидных данных.
/// </summary>
/// <typeparam name="TCommand">Тип команды.</typeparam>
/// <typeparam name="TResponse">Тип ответа команды.</typeparam>
/// <param name="inner">Декорируемый обработчик команды.</param>
/// <param name="validators">Зарегистрированные валидаторы для данной команды.</param>
public sealed class ValidationCommandHandlerDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner,
    IEnumerable<IValidator<TCommand>> validators)
    : ICommandHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    private readonly IValidator<TCommand>[] validatorsArray =
        validators as IValidator<TCommand>[] ?? validators.ToArray();

    /// <inheritdoc />
    public Task<Result<TResponse, DomainError>> Handle(TCommand command, CancellationToken cancellationToken)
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
            return Task.FromResult(Result.Failure<TResponse, DomainError>(
                FluentValidationResultMapper.ToDomainError(failures)));
        }

        return inner.Handle(command, cancellationToken);
    }
}
