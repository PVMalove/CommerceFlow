using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Catalog.Application.Decorators;

/// <summary>
/// Декоратор валидации на базе <see cref="FluentValidation"/> для <see cref="ICommandHandler{TCommand, TResponse}"/>.
/// Выполняет синхронные <see cref="IValidator{T}"/> (зарегистрированные как <c>Singleton</c>) до входа в обработчик
/// без аллокации async state machine и без аллокации списка ошибок на успешном пути.
/// </summary>
/// <typeparam name="TCommand">Тип команды.</typeparam>
/// <typeparam name="TResponse">Тип ответа команды.</typeparam>
/// <param name="inner">Декорируемый обработчик команды.</param>
/// <param name="validators">Зарегистрированные валидаторы FluentValidation для данной команды.</param>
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
        if (this.validatorsArray.Length == 0)
        {
            return inner.Handle(command, cancellationToken);
        }

        List<ValidationFailure>? failures = null;
        for (var index = 0; index < this.validatorsArray.Length; index++)
        {
            var validation = this.validatorsArray[index].Validate(command);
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
