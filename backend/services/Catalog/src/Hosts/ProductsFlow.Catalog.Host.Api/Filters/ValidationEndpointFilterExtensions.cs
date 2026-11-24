using FluentValidation;
using ProductsFlow.Catalog.Api.Http;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Catalog.Api.Filters;

/// <summary>
/// Высокопроизводительный фильтр валидации входящих HTTP-контрактов через <c>FluentValidation</c> (<c>Singleton</c>).
/// Индекс параметра <c>TRequest</c> и сам валидатор вычисляются один раз при старте маршрута
/// через <c>AddEndpointFilterFactory</c> (O(1) доступ на запрос, 0 рефлексии и 0 LINQ на горячем пути).
/// </summary>
public static class ValidationEndpointFilterExtensions
{
    /// <summary>
    /// Подключает декларативный фильтр <c>FluentValidation</c> для параметра маршрута типа <typeparamref name="TRequest"/>.
    /// При нарушении HTTP-контракта возвращает <c>422 Unprocessable Entity</c> до вызова обработчика маршрута.
    /// </summary>
    /// <typeparam name="TRequest">Тип входящего HTTP-запроса (тело JSON или <c>[AsParameters]</c> структура).</typeparam>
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
            var results = services.GetRequiredService<CatalogHttpResults>();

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

    private static int FindRequestParameterIndex<TRequest>(System.Reflection.MethodInfo methodInfo)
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
