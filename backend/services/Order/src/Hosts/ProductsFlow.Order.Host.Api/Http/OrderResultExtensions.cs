using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using IResult = Microsoft.AspNetCore.Http.IResult;

namespace ProductsFlow.Order.Host.Api.Http;

/// <summary>
/// Функциональные расширения сопоставления <see cref="Result{T, E}"/> и <see cref="UnitResult{E}"/>
/// в HTTP-ответы Order API, сохраняющие Minimal API эндпоинты компактными без дублирования ветвлений.
/// </summary>
public static class OrderResultExtensions
{
    /// <summary>
    /// Преобразует результат в <c>200 OK</c> (<c>ApiResponse&lt;T&gt;</c>) либо структурированный отказ <c>ErrorResponse</c>.
    /// </summary>
    /// <typeparam name="T">Тип полезной нагрузки успешного ответа.</typeparam>
    /// <param name="result">Результат CQRS-обработчика.</param>
    /// <param name="results">Фабрика HTTP-конвертов Order.</param>
    /// <returns>Минимальный HTTP-результат.</returns>
    public static IResult MatchOk<T>(this Result<T, DomainError> result, OrderHttpResults results) =>
        results.From(result, StatusCodes.Status200OK);

    /// <summary>
    /// Преобразует результат создания заказа в <c>201 Created</c> (<c>ApiResponse&lt;T&gt;</c>) либо отказ <c>ErrorResponse</c>.
    /// </summary>
    /// <typeparam name="T">Тип созданного ресурса.</typeparam>
    /// <param name="result">Результат команды создания.</param>
    /// <param name="results">Фабрика HTTP-конвертов Order.</param>
    /// <returns>Минимальный HTTP-результат.</returns>
    public static IResult MatchCreated<T>(this Result<T, DomainError> result, OrderHttpResults results) =>
        results.From(result, StatusCodes.Status201Created);

    /// <summary>
    /// Преобразует результат команды без возвращаемых данных в <c>200 OK</c> (<c>data: null</c>) либо отказ <c>ErrorResponse</c>.
    /// </summary>
    /// <param name="result">Результат команды.</param>
    /// <param name="results">Фабрика HTTP-конвертов Order.</param>
    /// <returns>Минимальный HTTP-результат.</returns>
    public static IResult MatchUnit(this UnitResult<DomainError> result, OrderHttpResults results) =>
        results.From(result);
}
