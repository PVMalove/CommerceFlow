using System.Text.Json;
using CSharpFunctionalExtensions;
using IResult = Microsoft.AspNetCore.Http.IResult;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Catalog.Api.Http;

/// <summary>
/// Преобразует результаты приложения в исходные HTTP-конверты <c>data/meta</c> и <c>error</c>.
/// </summary>
public sealed class CatalogHttpResults
{
    /// <summary>
    /// Возвращает данные либо безопасный структурированный отказ приложения.
    /// </summary>
    /// <typeparam name="T">Тип данных успешного ответа.</typeparam>
    /// <param name="result">Результат прикладного обработчика.</param>
    /// <param name="successStatus">HTTP-статус успеха; по умолчанию <c>200</c>.</param>
    /// <returns>JSON-ответ без привязки доменных типов к ASP.NET Core.</returns>
    public IResult From<T>(Result<T, DomainError> result, int successStatus = StatusCodes.Status200OK) =>
        result.IsSuccess
            ? Results.Json(new ApiResponse<T>(result.Value), statusCode: successStatus)
            : Error(result.Error);

    /// <summary>
    /// Возвращает пустые данные для успешно завершённой команды удаления.
    /// </summary>
    /// <param name="result">Результат команды без полезных данных.</param>
    /// <returns>Ответ с <c>data: null</c> либо структурированный отказ.</returns>
    public IResult From(UnitResult<DomainError> result) => result.IsSuccess
        ? Results.Json(new ApiResponse<object?>(null))
        : Error(result.Error);

    /// <summary>
    /// Сопоставляет отказ приложения с HTTP-статусом, сохраняя код и детали ошибки.
    /// </summary>
    /// <param name="error">Именованная ошибка приложения.</param>
    /// <returns>Структурированный ответ; недоступность Identity отображается в <c>503</c>.</returns>
    public IResult Error(DomainError error) => Results.Json(ApiErrors.FromDomain(error), statusCode:
        error.Code == "IDENTITY_UNAVAILABLE"
            ? StatusCodes.Status503ServiceUnavailable
            : ApiErrors.StatusCode(error.Type));

    /// <summary>
    /// Возвращает безопасный транспортный отказ без текста внутренних исключений.
    /// </summary>
    /// <param name="status">HTTP-статус отказа.</param>
    /// <param name="code">Устойчивый код ошибки.</param>
    /// <param name="message">Безопасное описание для клиента.</param>
    /// <param name="details">Ошибки полей либо <c>null</c>.</param>
    /// <returns>JSON-конверт ошибки.</returns>
    public IResult Failure(int status, string code, string message, IReadOnlyList<ErrorDetail>? details = null) =>
        Results.Json(new ErrorResponse(new ErrorBody(code, message, details)), statusCode: status);

    /// <summary>
    /// Возвращает ошибку структуры или типов HTTP-запроса.
    /// </summary>
    /// <param name="details">Ошибки публичных полей либо <c>null</c>.</param>
    /// <returns>Ответ <c>422</c> с кодом <c>VALIDATION_ERROR</c>.</returns>
    public IResult Validation(IReadOnlyList<ErrorDetail>? details = null) =>
        Failure(StatusCodes.Status422UnprocessableEntity, "VALIDATION_ERROR", "Некорректные данные запроса", details);

    /// <summary>
    /// Возвращает конверт для HTTP-отказа маршрутизации или входного протокола.
    /// </summary>
    /// <param name="status">Статус, установленный серверным конвейером.</param>
    /// <returns>JSON-ошибка с устойчивым именем HTTP-статуса.</returns>
    public IResult TransportError(int status) => Failure(status, status switch
    {
        404 => "NOT_FOUND", 405 => "METHOD_NOT_ALLOWED", 413 => "REQUEST_ENTITY_TOO_LARGE",
        415 => "UNSUPPORTED_MEDIA_TYPE", _ => "HTTP_ERROR"
    }, status == 404 ? "Ресурс не найден" : "HTTP-запрос отклонён");

    /// <summary>
    /// Возвращает ошибку привязки HTTP-полей без выдачи текста исключения и исходных значений запроса.
    /// </summary>
    /// <param name="context">Текущий маршрут и query-параметры.</param>
    /// <param name="exception">Ошибка привязки ASP.NET Core; используется только безопасное имя поля JSON.</param>
    /// <returns>Ответ <c>422</c> с публичным именем поля, если оно известно.</returns>
    public IResult InvalidRequest(HttpContext context, BadHttpRequestException exception)
    {
        string? field = null;
        if (context.Request.RouteValues.TryGetValue("productId", out var rawId) &&
            !Guid.TryParse(rawId?.ToString(), out _))
        {
            field = "product_id";
        }
        else if (context.Request.Path.Value?.EndsWith("/quote", StringComparison.Ordinal) == true
                 && !int.TryParse(context.Request.Query["quantity"], out _))
        {
            field = "quantity";
        }
        else if (exception.InnerException is JsonException json)
        {
            field = json.Path switch
            {
                "$.name" => "name", "$.price" => "price", "$.category" => "category", "$.description" => "description",
                _ => null
            };
        }

        return Validation([new ErrorDetail(field, "Некорректный тип или формат значения")]);
    }
}
