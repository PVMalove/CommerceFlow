using CSharpFunctionalExtensions;
using IResult = Microsoft.AspNetCore.Http.IResult;
using ProductsFlow.Catalog.Application.Images;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Api.Http;

/// <summary>
/// Функциональные расширения сопоставления <see cref="Result{T, E}"/> и <see cref="UnitResult{E}"/>
/// в HTTP-ответы Catalog, позволяющие сохранять Minimal API эндпоинты в 2–3 строки без дублирования ветвлений.
/// </summary>
public static class CatalogResultExtensions
{
    /// <summary>
    /// Преобразует результат в <c>200 OK</c> (<c>ApiResponse&lt;T&gt;</c>) либо структурированный отказ <c>ErrorResponse</c>.
    /// </summary>
    /// <typeparam name="T">Тип полезной нагрузки успешного ответа.</typeparam>
    /// <param name="result">Результат CQRS-обработчика.</param>
    /// <param name="results">Фабрика HTTP-конвертов Catalog.</param>
    /// <returns>Минимальный HTTP-результат.</returns>
    public static IResult MatchOk<T>(this Result<T, DomainError> result, CatalogHttpResults results) =>
        results.From(result, StatusCodes.Status200OK);

    /// <summary>
    /// Преобразует результат создания ресурса в <c>201 Created</c> (<c>ApiResponse&lt;T&gt;</c>) либо отказ <c>ErrorResponse</c>.
    /// </summary>
    /// <typeparam name="T">Тип созданного ресурса.</typeparam>
    /// <param name="result">Результат команды создания.</param>
    /// <param name="results">Фабрика HTTP-конвертов Catalog.</param>
    /// <returns>Минимальный HTTP-результат.</returns>
    public static IResult MatchCreated<T>(this Result<T, DomainError> result, CatalogHttpResults results) =>
        results.From(result, StatusCodes.Status201Created);

    /// <summary>
    /// Преобразует результат команды без возвращаемых данных в <c>200 OK</c> (<c>data: null</c>) либо отказ <c>ErrorResponse</c>.
    /// </summary>
    /// <param name="result">Результат команды.</param>
    /// <param name="results">Фабрика HTTP-конвертов Catalog.</param>
    /// <returns>Минимальный HTTP-результат.</returns>
    public static IResult MatchUnit(this UnitResult<DomainError> result, CatalogHttpResults results) =>
        results.From(result);

    /// <summary>
    /// Преобразует результат загрузки/замены изображения в <c>201 Created</c> (новое) или <c>200 OK</c> (замена).
    /// </summary>
    /// <param name="result">Результат команды загрузки изображения.</param>
    /// <param name="results">Фабрика HTTP-конвертов Catalog.</param>
    /// <returns>Минимальный HTTP-результат.</returns>
    public static IResult MatchImageMutation(
        this Result<ProductImageMutationView, DomainError> result,
        CatalogHttpResults results) =>
        result.IsSuccess
            ? results.From(result, result.Value.Replaced ? StatusCodes.Status200OK : StatusCodes.Status201Created)
            : results.Error(result.Error);

    /// <summary>
    /// Преобразует страницу витрины с двунаправленными курсорами (<c>next_cursor</c>, <c>prev_cursor</c>, <c>has_more</c>, <c>has_prev</c>).
    /// </summary>
    /// <typeparam name="T">Тип элемента страницы.</typeparam>
    /// <param name="result">Результат курсорного запроса.</param>
    /// <param name="results">Фабрика HTTP-конвертов Catalog.</param>
    /// <returns>Страница в формате <c>data/meta</c> либо ошибка.</returns>
    public static IResult MatchBidirectionalPage<T>(
        this Result<Page<T>, DomainError> result,
        CatalogHttpResults results)
    {
        if (result.IsFailure)
        {
            return results.Error(result.Error);
        }

        var page = result.Value;
        return Results.Json(new ApiResponse<IReadOnlyList<T>>(
            page.Items,
            new Dictionary<string, object?>(4)
            {
                ["next_cursor"] = page.PageInfo.NextCursor,
                ["prev_cursor"] = page.PageInfo.PrevCursor,
                ["has_more"] = page.PageInfo.HasMore,
                ["has_prev"] = page.PageInfo.HasPrev
            }));
    }

    /// <summary>
    /// Преобразует страницу полнотекстового поиска OpenSearch (<c>next_cursor</c>, <c>has_more</c>).
    /// </summary>
    /// <typeparam name="T">Тип элемента страницы.</typeparam>
    /// <param name="result">Результат поискового запроса.</param>
    /// <param name="results">Фабрика HTTP-конвертов Catalog.</param>
    /// <returns>Страница в формате <c>data/meta</c> либо ошибка.</returns>
    public static IResult MatchSearchPage<T>(
        this Result<Page<T>, DomainError> result,
        CatalogHttpResults results)
    {
        if (result.IsFailure)
        {
            return results.Error(result.Error);
        }

        var page = result.Value;
        return Results.Json(new ApiResponse<IReadOnlyList<T>>(
            page.Items,
            new Dictionary<string, object?>(2)
            {
                ["next_cursor"] = page.PageInfo.NextCursor,
                ["has_more"] = page.PageInfo.HasMore
            }));
    }

    /// <summary>
    /// Преобразует страницу кросс-сервисной витрины Read-Model (<c>next_cursor</c>, <c>has_more</c>, <c>has_prev</c>).
    /// </summary>
    /// <typeparam name="T">Тип карточки витрины.</typeparam>
    /// <param name="result">Результат запроса Read-Model витрины.</param>
    /// <param name="results">Фабрика HTTP-конвертов Catalog.</param>
    /// <returns>Страница в формате <c>data/meta</c> либо ошибка.</returns>
    public static IResult MatchCardsPage<T>(
        this Result<Page<T>, DomainError> result,
        CatalogHttpResults results)
    {
        if (result.IsFailure)
        {
            return results.Error(result.Error);
        }

        var page = result.Value;
        return Results.Json(new ApiResponse<IReadOnlyList<T>>(
            page.Items,
            new Dictionary<string, object?>(3)
            {
                ["next_cursor"] = page.PageInfo.NextCursor,
                ["has_more"] = page.PageInfo.HasMore,
                ["has_prev"] = page.PageInfo.HasPrev
            }));
    }
}
