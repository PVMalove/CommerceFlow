using System.Reflection;
using FluentValidation;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Order.Host.Api.Http;

namespace ProductsFlow.Order.Host.Api.Filters;

/// <summary>
/// Высокопроизводительный фильтр валидации входящих HTTP-контрактов через <c>FluentValidation</c> (<c>Singleton</c>).
/// Индекс параметра <c>TRequest</c> и экземпляр валидатора вычисляются один раз при старте маршрута
/// через <c>AddEndpointFilterFactory</c> (O(1) доступ на запрос, 0 рефлексии и 0 LINQ на горячем пути).
/// </summary>
public static class ValidationEndpointFilterExtensions
{
    /// <summary>
    /// Подключает декларативный фильтр <c>FluentValidation</c> для параметра маршрута типа <typeparamref name="TRequest"/>.
    /// При нарушении HTTP-контракта возвращает <c>422 Unprocessable Entity</c> до входа в CQRS-обработчик.
    /// </summary>
    /// <typeparam name="TRequest">Тип входящего HTTP-запроса.</typeparam>
    /// <param name="builder">Строитель Minimal API маршрута.</param>
    /// <returns>Тот же строитель для цепочки метаданных.</returns>
    public static RouteHandlerBuilder WithRequestValidation<TRequest>(this RouteHandlerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddEndpointFilterFactory(static (factoryContext, next) =>
        {
            var parameterIndex = FindRequestParameterIndex<TRequest>(factoryContext.MethodInfo);
            var services = factoryContext.ApplicationServices;
            var validator = services.GetRequiredService<IValidator<TRequest>>();
            var results = services.GetRequiredService<OrderHttpResults>();

            return invocationContext =>
            {
                var request = invocationContext.GetArgument<TRequest>(parameterIndex);
                if (request is null)
                {
                    return ValueTask.FromResult<object?>(
                        results.Validation([new ErrorDetail(null, "Тело запроса обязательно")]));
                }

                var validation = validator.Validate(request);
                if (validation.IsValid)
                {
                    return next(invocationContext);
                }

                var details = new ErrorDetail[validation.Errors.Count];
                for (var index = 0; index < validation.Errors.Count; index++)
                {
                    var failure = validation.Errors[index];
                    var field = string.IsNullOrWhiteSpace(failure.PropertyName) ? null : failure.PropertyName;
                    details[index] = new ErrorDetail(field, failure.ErrorMessage);
                }

                return ValueTask.FromResult<object?>(results.Validation(details));
            };
        });
    }

    private static int FindRequestParameterIndex<TRequest>(MethodInfo methodInfo)
    {
        var parameters = methodInfo.GetParameters();
        for (var index = 0; index < parameters.Length; index++)
        {
            if (parameters[index].ParameterType == typeof(TRequest))
            {
                return index;
            }
        }

        throw new InvalidOperationException(
            $"Endpoint handler '{methodInfo.Name}' does not declare a parameter of type '{typeof(TRequest).Name}'.");
    }
}
