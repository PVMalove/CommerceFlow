using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Catalog.Application.Decorators;

/// <summary>
/// Декоратор валидации на базе <see cref="FluentValidation"/> для <see cref="IQueryHandler{TQuery, TResponse}"/>.
/// </summary>
/// <typeparam name="TQuery">Тип запроса.</typeparam>
/// <typeparam name="TResponse">Тип ответа.</typeparam>
/// <param name="inner">Декорируемый обработчик запроса.</param>
/// <param name="validators">Зарегистрированные валидаторы FluentValidation для данного запроса.</param>
public sealed class ValidationQueryHandlerDecorator<TQuery, TResponse>(
    IQueryHandler<TQuery, TResponse> inner,
    IEnumerable<IValidator<TQuery>> validators)
    : IQueryHandler<TQuery, TResponse>
    where TQuery : IQuery<TResponse>
{
    private readonly IValidator<TQuery>[] validatorsArray =
        validators as IValidator<TQuery>[] ?? validators.ToArray();

    /// <inheritdoc />
    public Task<Result<TResponse, DomainError>> Handle(TQuery query, CancellationToken cancellationToken)
    {
        if (this.validatorsArray.Length == 0)
        {
            return inner.Handle(query, cancellationToken);
        }

        List<ValidationFailure>? failures = null;
        for (var index = 0; index < this.validatorsArray.Length; index++)
        {
            var validation = this.validatorsArray[index].Validate(query);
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

        return inner.Handle(query, cancellationToken);
    }
}
