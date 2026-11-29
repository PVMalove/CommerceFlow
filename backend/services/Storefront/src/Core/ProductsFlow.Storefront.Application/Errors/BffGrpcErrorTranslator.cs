using Grpc.Core;
using ProductsFlow.Contracts.Grpc;

namespace ProductsFlow.Storefront.Application.Errors;

/// <summary>
/// Детерминированный переводчик gRPC-ошибок (<c>google.rpc.Status</c> + <c>ErrorInfo</c> + <c>BadRequest</c>)
/// в публичные HTTP-коды и безопасные сообщения BFF строго по таблице <c>bff-spec.md</c> §8.2 и §8.5.
/// </summary>
public static class BffGrpcErrorTranslator
{
    private const string CatalogDomain = "productsflow.catalog.v1";
    private const string OrderDomain = "productsflow.order.v1";
    private const string IdentityDomain = "productsflow.identity.v1";

    /// <summary>
    /// Переводит <see cref="RpcException"/> внутреннего сервиса в нормализованную ошибку <see cref="BffError"/>.
    /// Неизвестные пары <c>(domain, reason)</c> не передают текст апстрима наружу и возвращают <c>502 bad_gateway</c>.
    /// </summary>
    /// <param name="exception">Исключение gRPC-вызова.</param>
    /// <param name="isBodyRequest"><c>true</c> для мутаций с JSON-телом (валидация полей → 422 <c>invalid_body</c>); <c>false</c> для query/path (400 <c>invalid_query</c>).</param>
    /// <returns>Нормализованная публичная ошибка BFF.</returns>
    public static BffError Translate(RpcException exception, bool isBodyRequest = false)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception.StatusCode == StatusCode.DeadlineExceeded)
        {
            return BffErrors.UpstreamTimeout();
        }

        if (exception.StatusCode == StatusCode.Unavailable)
        {
            return BffErrors.UpstreamUnavailable();
        }

        if (exception.StatusCode == StatusCode.ResourceExhausted)
        {
            return BffErrors.RateLimited();
        }

        if (GrpcRichStatus.TryReadError(exception, out var rich) && rich is not null)
        {
            var details = MapDetails(rich.FieldViolations);
            var mapped = TranslateKnownReason(rich.Domain, rich.Reason, isBodyRequest, details);
            if (mapped is not null)
            {
                return mapped;
            }
        }

        return exception.StatusCode switch
        {
            StatusCode.Unauthenticated => BffErrors.Unauthenticated(),
            StatusCode.PermissionDenied => BffErrors.Forbidden(),
            StatusCode.InvalidArgument => isBodyRequest
                ? BffErrors.InvalidBody("Проверьте корректность полей запроса.")
                : BffErrors.InvalidQuery("Проверьте корректность параметров запроса."),
            _ => BffErrors.BadGateway()
        };
    }

    private static BffError? TranslateKnownReason(
        string domain,
        string reason,
        bool isBodyRequest,
        IReadOnlyList<BffErrorDetail>? details)
    {
        var normalizedReason = reason.Trim().ToUpperInvariant();

        if (string.Equals(domain, CatalogDomain, StringComparison.Ordinal))
        {
            return normalizedReason switch
            {
                "PRODUCT_NOT_FOUND" => BffErrors.ProductNotFound(),
                "INVALID_CURSOR" => BffErrors.InvalidCursor(),
                "INVALID_PRICE_RANGE" or "INVALID_SEARCH_QUERY" or "INVALID_LIMIT" or "INVALID_PRODUCT_ID" or "INVALID_BATCH" =>
                    BffErrors.InvalidQuery("Некорректные параметры запроса каталога.", details),
                "SEARCH_UNAVAILABLE" => BffErrors.UpstreamUnavailable("Поиск временно недоступен. Повторите позже."),
                _ => null
            };
        }

        if (string.Equals(domain, OrderDomain, StringComparison.Ordinal))
        {
            return normalizedReason switch
            {
                "UNAUTHENTICATED" => BffErrors.Unauthenticated(),
                "FORBIDDEN" => BffErrors.Forbidden(),
                "EMPTY_CART" => BffErrors.EmptyCart(),
                "CART_VERSION_CONFLICT" => BffErrors.CartVersionConflict(),
                "CHECKOUT_TOTAL_CHANGED" => BffErrors.CheckoutTotalChanged(),
                "LINE_LOCKED" => BffErrors.LineLocked(),
                "IDEMPOTENCY_KEY_CONFLICT" => BffErrors.IdempotencyKeyConflict(),
                "IDEMPOTENCY_KEY_EXPIRED" => BffErrors.IdempotencyKeyExpired(),
                "CHECKOUT_RESULT_UNKNOWN" => BffErrors.CheckoutResultUnknown(),
                "CART_LINE_NOT_FOUND" => BffErrors.CartLineNotFound(),
                "ORDER_NOT_FOUND" => BffErrors.OrderNotFound(),
                "ORDER_CANNOT_CANCEL" => BffErrors.OrderCannotCancel(),
                "CATALOG_UNAVAILABLE" => BffErrors.UpstreamUnavailable("Не удалось получить актуальные цены каталога. Повторите позже."),
                "INVALID_QUANTITY" or "INVALID_CHECKOUT_REQUEST" or "INVALID_PRODUCT_ID" or "INVALID_LINE_ID" or "INVALID_ORDER_ID" or "INVALID_CART_VERSION" or "INVALID_IDEMPOTENCY_KEY" or "INVALID_REQUEST" =>
                    isBodyRequest
                        ? BffErrors.InvalidBody("Некорректные данные запроса.", details)
                        : BffErrors.InvalidQuery("Некорректные параметры запроса.", details),
                _ => null
            };
        }

        if (string.Equals(domain, IdentityDomain, StringComparison.Ordinal))
        {
            return normalizedReason switch
            {
                "UNAUTHENTICATED" => BffErrors.Unauthenticated(),
                "USER_NOT_FOUND" or "PROFILE_NOT_FOUND" or "USER_INACTIVE" => BffErrors.Forbidden("Профиль покупателя недоступен."),
                "FORBIDDEN" => BffErrors.Forbidden(),
                _ => null
            };
        }

        return null;
    }

    private static IReadOnlyList<BffErrorDetail>? MapDetails(IReadOnlyList<GrpcFieldViolation> violations)
    {
        if (violations.Count == 0)
        {
            return null;
        }

        var result = new BffErrorDetail[violations.Count];
        for (var i = 0; i < violations.Count; i++)
        {
            var violation = violations[i];
            var field = string.IsNullOrWhiteSpace(violation.Field) ? "request" : violation.Field.Trim();
            var code = string.IsNullOrWhiteSpace(violation.Reason)
                ? "invalid_value"
                : violation.Reason.Trim().ToLowerInvariant();
            result[i] = new BffErrorDetail(field, code, "Некорректное значение поля.");
        }

        return result;
    }
}
