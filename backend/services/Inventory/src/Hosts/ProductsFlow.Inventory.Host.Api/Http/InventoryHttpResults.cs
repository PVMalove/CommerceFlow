using System.Text.Json;
using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Http;
using IResult = Microsoft.AspNetCore.Http.IResult;

namespace ProductsFlow.Inventory.Host.Api.Http;

/// <summary>
/// Структурированные журналы HTTP-хоста Inventory через <c>[LoggerMessage]</c> (0 боксинга, без секретов).
/// </summary>
internal static partial class InventoryApiLog
{
    [LoggerMessage(
        EventId = 6201,
        Level = LogLevel.Error,
        Message = "Unhandled HTTP exception in Inventory API on {Method} {Path}")]
    internal static partial void UnhandledHttpException(ILogger logger, string method, string path, Exception exception);
}

/// <summary>
/// Преобразует результаты CQRS-обработчиков Inventory в стандартные HTTP-конверты <c>data/meta</c> и <c>error</c>.
/// </summary>
public sealed class InventoryHttpResults
{
    /// <summary>
    /// Возвращает данные либо структурированный отказ приложения.
    /// </summary>
    /// <typeparam name="T">Тип данных ответа.</typeparam>
    /// <param name="result">Результат прикладного обработчика.</param>
    /// <param name="successStatus">HTTP-статус успеха (по умолчанию <c>200</c>).</param>
    /// <returns>JSON-ответ.</returns>
    public IResult From<T>(Result<T, DomainError> result, int successStatus = StatusCodes.Status200OK) =>
        result.IsSuccess
            ? Results.Json(new ApiResponse<T>(result.Value), statusCode: successStatus)
            : Error(result.Error);

    /// <summary>
    /// Возвращает <c>data: null</c> либо структурированный отказ для команд без значения.
    /// </summary>
    /// <param name="result">Результат команды.</param>
    /// <returns>JSON-ответ.</returns>
    public IResult From(UnitResult<DomainError> result) =>
        result.IsSuccess
            ? Results.Json(new ApiResponse<object?>(null))
            : Error(result.Error);

    /// <summary>
    /// Сопоставляет <see cref="DomainError"/> с HTTP-статусом и конвертом ошибки.
    /// </summary>
    /// <param name="error">Доменная или прикладная ошибка.</param>
    /// <returns>JSON-ответ ошибки.</returns>
    public IResult Error(DomainError error) =>
        Results.Json(ApiErrors.FromDomain(error), statusCode: ApiErrors.StatusCode(error.Type));

    /// <summary>
    /// Возвращает безопасный транспортный отказ без раскрытия внутренних исключений.
    /// </summary>
    /// <param name="status">HTTP-статус.</param>
    /// <param name="code">Устойчивый код ошибки.</param>
    /// <param name="message">Безопасное сообщение.</param>
    /// <param name="details">Ошибки полей либо <c>null</c>.</param>
    /// <returns>JSON-ответ ошибки.</returns>
    public IResult Failure(int status, string code, string message, IReadOnlyList<ErrorDetail>? details = null) =>
        Results.Json(new ErrorResponse(new ErrorBody(code, message, details)), statusCode: status);

    /// <summary>
    /// Возвращает ответ <c>422 Unprocessable Entity</c> с кодом <c>VALIDATION_ERROR</c>.
    /// </summary>
    /// <param name="details">Ошибки публичных полей.</param>
    /// <returns>JSON-ответ <c>422</c>.</returns>
    public IResult Validation(IReadOnlyList<ErrorDetail>? details = null) =>
        Failure(StatusCodes.Status422UnprocessableEntity, "VALIDATION_ERROR", "Некорректные данные запроса", details);

    /// <summary>
    /// Возвращает конверт для транспортного HTTP-отказа (404/405/413/415).
    /// </summary>
    /// <param name="status">HTTP-статус.</param>
    /// <returns>JSON-ответ ошибки.</returns>
    public IResult TransportError(int status) => Failure(status, status switch
    {
        404 => "NOT_FOUND",
        405 => "METHOD_NOT_ALLOWED",
        413 => "REQUEST_ENTITY_TOO_LARGE",
        415 => "UNSUPPORTED_MEDIA_TYPE",
        _ => "HTTP_ERROR"
    }, status == 404 ? "Ресурс не найден" : "HTTP-запрос отклонён");

    /// <summary>
    /// Возвращает <c>422</c> при ошибке привязки параметров маршрута или JSON-тела.
    /// </summary>
    /// <param name="context">Контекст HTTP-запроса.</param>
    /// <param name="exception">Исключение привязки ASP.NET Core.</param>
    /// <returns>JSON-ответ <c>422</c> с безопасным именем поля.</returns>
    public IResult InvalidRequest(HttpContext context, BadHttpRequestException exception)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(exception);

        string? field = null;
        if (context.Request.RouteValues.TryGetValue("productId", out var rawProductId)
            && !Guid.TryParse(rawProductId?.ToString(), out _))
        {
            field = "product_id";
        }
        else if (context.Request.RouteValues.TryGetValue("orderId", out var rawOrderId)
                 && !Guid.TryParse(rawOrderId?.ToString(), out _))
        {
            field = "order_id";
        }
        else if (exception.InnerException is JsonException json)
        {
            field = json.Path switch
            {
                "$.delta" => "delta",
                "$.reason" => "reason",
                _ => null
            };
        }

        return Validation([new ErrorDetail(field, "Некорректный тип или формат значения")]);
    }
}
