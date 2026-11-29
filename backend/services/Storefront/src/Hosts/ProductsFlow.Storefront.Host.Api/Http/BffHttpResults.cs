using System.Text.Json;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Application.Dtos;
using ProductsFlow.Storefront.Application.Errors;
using ProductsFlow.Storefront.Host.Api.Auth;

namespace ProductsFlow.Storefront.Host.Api.Http;

/// <summary>
/// Построитель HTTP-ответов BFF в едином JSON-конверте (<c>{"data": ..., "meta": ...}</c> и <c>{"error": {...}}</c>)
/// с обязательными заголовками канала (<c>Cache-Control: no-store</c>, <c>WWW-Authenticate: Bearer</c>, <c>Location</c>, <c>Retry-After</c>).
/// </summary>
public sealed class BffHttpResults
{
    private static readonly object EmptyMeta = new();

    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = false
    };

    /// <summary>Возвращает 200 OK с конвертом <c>{"data": data, "meta": {}}</c>.</summary>
    public IResult Ok<T>(HttpContext context, T data, bool noStore = false)
    {
        ApplyNoStore(context, noStore);
        return Results.Json(new BffApiResponse<T, object>(data, EmptyMeta), statusCode: StatusCodes.Status200OK);
    }

    /// <summary>Возвращает 200 OK с готовым конвертом <see cref="BffApiResponse{TData, TMeta}"/>.</summary>
    public IResult OkEnvelope<TData, TMeta>(
        HttpContext context,
        BffApiResponse<TData, TMeta> envelope,
        bool noStore = false)
    {
        ApplyNoStore(context, noStore);
        return Results.Json(envelope, statusCode: StatusCodes.Status200OK);
    }

    /// <summary>Возвращает 201 Created или 200 OK с заголовком <c>Location</c> текущего канала.</summary>
    public IResult OrderWithLocation(
        HttpContext context,
        OrderDto order,
        BffChannel channel,
        int statusCode)
    {
        ApplyNoStore(context, noStore: true);
        var prefix = channel == BffChannel.Web ? "/api/web/v1" : "/api/ios/v1";
        context.Response.Headers.Location = $"{prefix}/orders/{order.OrderId}";
        return Results.Json(new BffApiResponse<OrderDto, object>(order, EmptyMeta), statusCode: statusCode);
    }

    /// <summary>Возвращает 204 No Content с <c>Cache-Control: no-store</c>.</summary>
    public IResult NoContentNoStore(HttpContext context)
    {
        ApplyNoStore(context, noStore: true);
        return Results.StatusCode(StatusCodes.Status204NoContent);
    }

    /// <summary>Возвращает нормализованный JSON-ответ ошибки с заголовками канала.</summary>
    public IResult Failure(HttpContext context, BffError error, BffChannel channel, bool noStore = false)
    {
        ArgumentNullException.ThrowIfNull(error);
        ApplyNoStore(context, noStore);

        if (error.HttpStatusCode == StatusCodes.Status401Unauthorized && channel == BffChannel.Ios)
        {
            context.Response.Headers.WWWAuthenticate = "Bearer";
        }

        if (error.RetryAfterSeconds is { } retryAfter && retryAfter > 0)
        {
            context.Response.Headers.RetryAfter = retryAfter.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return Results.Json(error.ToResponse(), statusCode: error.HttpStatusCode);
    }

    /// <summary>
    /// Проверяет <c>Content-Type: application/json</c> (иначе <c>415 unsupported_media_type</c>)
    /// и безопасно десериализует тело запроса (иначе <c>422 invalid_body</c>).
    /// </summary>
    public async Task<BffOutcome<TBody>> ReadJsonBodyAsync<TBody>(
        HttpContext context,
        CancellationToken cancellationToken)
        where TBody : class
    {
        if (!context.Request.HasJsonContentType())
        {
            return BffOutcome<TBody>.Failure(BffErrors.UnsupportedMediaType());
        }

        try
        {
            var body = await JsonSerializer.DeserializeAsync<TBody>(
                context.Request.Body,
                ReadJsonOptions,
                cancellationToken);
            if (body is null)
            {
                return BffOutcome<TBody>.Failure(BffErrors.InvalidBody("Тело JSON-запроса не может быть пустым."));
            }

            return BffOutcome<TBody>.Success(body);
        }
        catch (JsonException)
        {
            return BffOutcome<TBody>.Failure(BffErrors.InvalidBody("Некорректный формат JSON в теле запроса."));
        }
    }

    /// <summary>Устанавливает заголовок <c>Cache-Control: no-store</c>, если требуется.</summary>
    public static void ApplyNoStore(HttpContext context, bool noStore)
    {
        if (noStore)
        {
            context.Response.Headers.CacheControl = "no-store";
        }
    }
}
