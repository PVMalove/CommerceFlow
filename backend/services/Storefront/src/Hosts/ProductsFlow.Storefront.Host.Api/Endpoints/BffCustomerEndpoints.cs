using System.Globalization;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application.Dtos;
using ProductsFlow.Storefront.Application.Errors;
using ProductsFlow.Storefront.Application.Services;
using ProductsFlow.Storefront.Host.Api.Auth;
using ProductsFlow.Storefront.Host.Api.Http;

namespace ProductsFlow.Storefront.Host.Api.Endpoints;

/// <summary>
/// Регистрирует все 13 клиентских маршрутов BFF (<c>Catalog</c>, <c>Profile</c>, <c>Cart</c>, <c>Orders</c>)
/// под общим префиксом канала (<c>/api/web/v1</c> или <c>/api/ios/v1</c>) с единым контрактом,
/// поканальной аутентификацией/CSRF, бюджетами таймаутов и Bulkhead-ограничителями конкурентности.
/// </summary>
public static class BffCustomerEndpoints
{
    private const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>
    /// Регистрирует 13 клиентских маршрутов для указанного канала (<see cref="BffChannel.Web"/> или <see cref="BffChannel.Ios"/>).
    /// </summary>
    public static RouteGroupBuilder MapBffCustomerEndpoints(
        this RouteGroupBuilder group,
        BffChannel channel)
    {
        ArgumentNullException.ThrowIfNull(group);
        var namePrefix = channel == BffChannel.Web ? "Web" : "Ios";

        // 1. GET /catalog/products
        group.MapGet("/catalog/products", async (
            HttpContext context,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Catalog);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel);
            }

            if (!TryParseCatalogListQuery(context.Request.Query, out var query, out var parseError))
            {
                return results.Failure(context, parseError!, channel);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.FastReadRouteTimeoutMs);
            var outcome = await facade.ListProductsAsync(query!, cts.Token);
            return outcome.IsSuccess
                ? results.OkEnvelope(context, outcome.Value!, noStore: false)
                : results.Failure(context, outcome.Error!, channel);
        }).WithName($"{namePrefix}ListCatalogProducts");

        // 2. GET /catalog/products/{product_id}
        group.MapGet("/catalog/products/{product_id}", async (
            string product_id,
            HttpContext context,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Catalog);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel);
            }

            if (!TryParseUuid(product_id, "product_id", out var productId, out var parseError))
            {
                return results.Failure(context, parseError!, channel);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.FastReadRouteTimeoutMs);
            var outcome = await facade.GetProductAsync(productId, tenantId: null, cts.Token);
            return outcome.IsSuccess
                ? results.Ok(context, outcome.Value!, noStore: false)
                : results.Failure(context, outcome.Error!, channel);
        }).WithName($"{namePrefix}GetCatalogProduct");

        // 3. GET /catalog/search
        group.MapGet("/catalog/search", async (
            HttpContext context,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Catalog);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel);
            }

            if (!TryParseSearchQuery(context.Request.Query, out var query, out var parseError))
            {
                return results.Failure(context, parseError!, channel);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.SearchAndProfileRouteTimeoutMs);
            var outcome = await facade.SearchProductsAsync(query!, cts.Token);
            return outcome.IsSuccess
                ? results.OkEnvelope(context, outcome.Value!, noStore: false)
                : results.Failure(context, outcome.Error!, channel);
        }).WithName($"{namePrefix}SearchCatalogProducts");

        // 4. GET /me
        group.MapGet("/me", async (
            HttpContext context,
            BffChannelAuthenticator authenticator,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Customer);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel, noStore: true);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.SearchAndProfileRouteTimeoutMs);
            var auth = await authenticator.AuthenticateAsync(context, channel, requireCsrf: false, cts.Token);
            if (auth.IsFailure)
            {
                return results.Failure(context, auth.Error!, channel, noStore: true);
            }

            var outcome = await facade.GetProfileAsync(auth.Value!.SubjectToken, cts.Token);
            return outcome.IsSuccess
                ? results.Ok(context, outcome.Value!, noStore: true)
                : results.Failure(context, outcome.Error!, channel, noStore: true);
        }).WithName($"{namePrefix}GetCurrentProfile");

        // 5. GET /cart
        group.MapGet("/cart", async (
            HttpContext context,
            BffChannelAuthenticator authenticator,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Customer);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel, noStore: true);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.FastReadRouteTimeoutMs);
            var auth = await authenticator.AuthenticateAsync(context, channel, requireCsrf: false, cts.Token);
            if (auth.IsFailure)
            {
                return results.Failure(context, auth.Error!, channel, noStore: true);
            }

            var outcome = await facade.GetCartAsync(auth.Value!.SubjectToken, tenantId: null, cts.Token);
            return outcome.IsSuccess
                ? results.OkEnvelope(context, outcome.Value!, noStore: true)
                : results.Failure(context, outcome.Error!, channel, noStore: true);
        }).WithName($"{namePrefix}GetCart");

        // 6. POST /cart/lines
        group.MapPost("/cart/lines", async (
            HttpContext context,
            BffChannelAuthenticator authenticator,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Customer);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel, noStore: true);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.MutationAndQuoteRouteTimeoutMs);
            var auth = await authenticator.AuthenticateAsync(context, channel, requireCsrf: true, cts.Token);
            if (auth.IsFailure)
            {
                return results.Failure(context, auth.Error!, channel, noStore: true);
            }

            var bodyOutcome = await results.ReadJsonBodyAsync<AddCartLineBody>(context, cts.Token);
            if (bodyOutcome.IsFailure)
            {
                return results.Failure(context, bodyOutcome.Error!, channel, noStore: true);
            }

            var body = bodyOutcome.Value!;
            if (!Guid.TryParse(body.ProductId?.Trim(), out var productId))
            {
                productId = Guid.Empty;
            }

            var outcome = await facade.AddCartLineAsync(
                auth.Value!.SubjectToken,
                productId,
                body.Quantity ?? 0,
                tenantId: null,
                cts.Token);
            return outcome.IsSuccess
                ? results.Ok(context, outcome.Value!, noStore: true)
                : results.Failure(context, outcome.Error!, channel, noStore: true);
        }).WithName($"{namePrefix}AddCartLine");

        // 7. PUT /cart/lines/{line_id}
        group.MapPut("/cart/lines/{line_id}", async (
            string line_id,
            HttpContext context,
            BffChannelAuthenticator authenticator,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Customer);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel, noStore: true);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.MutationAndQuoteRouteTimeoutMs);
            var auth = await authenticator.AuthenticateAsync(context, channel, requireCsrf: true, cts.Token);
            if (auth.IsFailure)
            {
                return results.Failure(context, auth.Error!, channel, noStore: true);
            }

            if (!TryParseUuid(line_id, "line_id", out var lineId, out var parseError))
            {
                return results.Failure(context, parseError!, channel, noStore: true);
            }

            var bodyOutcome = await results.ReadJsonBodyAsync<UpdateCartLineBody>(context, cts.Token);
            if (bodyOutcome.IsFailure)
            {
                return results.Failure(context, bodyOutcome.Error!, channel, noStore: true);
            }

            var outcome = await facade.UpdateCartLineQuantityAsync(
                auth.Value!.SubjectToken,
                lineId,
                bodyOutcome.Value!.Quantity ?? 0,
                tenantId: null,
                cts.Token);
            return outcome.IsSuccess
                ? results.Ok(context, outcome.Value!, noStore: true)
                : results.Failure(context, outcome.Error!, channel, noStore: true);
        }).WithName($"{namePrefix}UpdateCartLine");

        // 8. DELETE /cart/lines/{line_id}
        group.MapDelete("/cart/lines/{line_id}", async (
            string line_id,
            HttpContext context,
            BffChannelAuthenticator authenticator,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Customer);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel, noStore: true);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.MutationAndQuoteRouteTimeoutMs);
            var auth = await authenticator.AuthenticateAsync(context, channel, requireCsrf: true, cts.Token);
            if (auth.IsFailure)
            {
                return results.Failure(context, auth.Error!, channel, noStore: true);
            }

            if (!TryParseUuid(line_id, "line_id", out var lineId, out var parseError))
            {
                return results.Failure(context, parseError!, channel, noStore: true);
            }

            var outcome = await facade.RemoveCartLineAsync(auth.Value!.SubjectToken, lineId, tenantId: null, cts.Token);
            return outcome.IsSuccess
                ? results.NoContentNoStore(context)
                : results.Failure(context, outcome.Error!, channel, noStore: true);
        }).WithName($"{namePrefix}RemoveCartLine");

        // 9. GET /orders/checkout-quote
        group.MapGet("/orders/checkout-quote", async (
            HttpContext context,
            BffChannelAuthenticator authenticator,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Checkout);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel, noStore: true);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.MutationAndQuoteRouteTimeoutMs);
            var auth = await authenticator.AuthenticateAsync(context, channel, requireCsrf: false, cts.Token);
            if (auth.IsFailure)
            {
                return results.Failure(context, auth.Error!, channel, noStore: true);
            }

            var rawCartVersion = context.Request.Query["cart_version"].ToString();
            if (!TryParseUuid(rawCartVersion, "cart_version", out var cartVersion, out var parseError))
            {
                return results.Failure(context, parseError!, channel, noStore: true);
            }

            var outcome = await facade.GetCheckoutQuoteAsync(auth.Value!.SubjectToken, cartVersion, tenantId: null, cts.Token);
            return outcome.IsSuccess
                ? results.Ok(context, outcome.Value!, noStore: true)
                : results.Failure(context, outcome.Error!, channel, noStore: true);
        }).WithName($"{namePrefix}GetCheckoutQuote");

        // 10. POST /orders/checkout
        group.MapPost("/orders/checkout", async (
            HttpContext context,
            BffChannelAuthenticator authenticator,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Checkout);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel, noStore: true);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.CheckoutRouteTimeoutMs);
            var auth = await authenticator.AuthenticateAsync(context, channel, requireCsrf: true, cts.Token);
            if (auth.IsFailure)
            {
                return results.Failure(context, auth.Error!, channel, noStore: true);
            }

            var rawIdempotencyKey = context.Request.Headers[IdempotencyKeyHeader].ToString();
            if (!TryParseUuid(rawIdempotencyKey, "idempotency_key", out var idempotencyKey, out var keyError))
            {
                return results.Failure(context, keyError!, channel, noStore: true);
            }

            var bodyOutcome = await results.ReadJsonBodyAsync<CheckoutBody>(context, cts.Token);
            if (bodyOutcome.IsFailure)
            {
                return results.Failure(context, bodyOutcome.Error!, channel, noStore: true);
            }

            var body = bodyOutcome.Value!;
            if (!Guid.TryParse(body.CartVersion?.Trim(), out var cartVersion))
            {
                cartVersion = Guid.Empty;
            }

            var input = new CheckoutInputDto(
                idempotencyKey,
                cartVersion,
                body.ExpectedTotal?.AmountMinor ?? 0,
                body.ExpectedTotal?.Currency ?? string.Empty,
                body.PaymentMethodToken ?? string.Empty);

            var outcome = await facade.CheckoutAsync(auth.Value!.SubjectToken, input, tenantId: null, cts.Token);
            return outcome.IsSuccess
                ? results.OrderWithLocation(context, outcome.Value!.Order, channel, StatusCodes.Status201Created)
                : results.Failure(context, outcome.Error!, channel, noStore: true);
        }).WithName($"{namePrefix}CheckoutOrder");

        // 11. GET /orders/checkout-result
        group.MapGet("/orders/checkout-result", async (
            HttpContext context,
            BffChannelAuthenticator authenticator,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Checkout);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel, noStore: true);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.FastReadRouteTimeoutMs);
            var auth = await authenticator.AuthenticateAsync(context, channel, requireCsrf: false, cts.Token);
            if (auth.IsFailure)
            {
                return results.Failure(context, auth.Error!, channel, noStore: true);
            }

            var rawIdempotencyKey = context.Request.Headers[IdempotencyKeyHeader].ToString();
            if (!TryParseUuid(rawIdempotencyKey, "idempotency_key", out var idempotencyKey, out var keyError))
            {
                return results.Failure(context, keyError!, channel, noStore: true);
            }

            var outcome = await facade.GetCheckoutResultAsync(auth.Value!.SubjectToken, idempotencyKey, tenantId: null, cts.Token);
            return outcome.IsSuccess
                ? results.OrderWithLocation(context, outcome.Value!, channel, StatusCodes.Status200OK)
                : results.Failure(context, outcome.Error!, channel, noStore: true);
        }).WithName($"{namePrefix}GetCheckoutResult");

        // 12. GET /orders/{order_id}
        group.MapGet("/orders/{order_id}", async (
            string order_id,
            HttpContext context,
            BffChannelAuthenticator authenticator,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Customer);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel, noStore: true);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.FastReadRouteTimeoutMs);
            var auth = await authenticator.AuthenticateAsync(context, channel, requireCsrf: false, cts.Token);
            if (auth.IsFailure)
            {
                return results.Failure(context, auth.Error!, channel, noStore: true);
            }

            if (!TryParseUuid(order_id, "order_id", out var orderId, out var parseError))
            {
                return results.Failure(context, parseError!, channel, noStore: true);
            }

            var outcome = await facade.GetOrderAsync(auth.Value!.SubjectToken, orderId, tenantId: null, cts.Token);
            return outcome.IsSuccess
                ? results.Ok(context, outcome.Value!, noStore: true)
                : results.Failure(context, outcome.Error!, channel, noStore: true);
        }).WithName($"{namePrefix}GetOrder");

        // 13. POST /orders/{order_id}/cancel
        group.MapPost("/orders/{order_id}/cancel", async (
            string order_id,
            HttpContext context,
            BffChannelAuthenticator authenticator,
            BffCustomerFacade facade,
            BffConcurrencyLimiter limiter,
            IOptionsMonitor<BffApiOptions> options,
            BffHttpResults results,
            CancellationToken cancellationToken) =>
        {
            using var gate = limiter.TryEnter(BffConcurrencyBucket.Customer);
            if (gate is null)
            {
                return results.Failure(context, BffErrors.UpstreamUnavailable(), channel, noStore: true);
            }

            using var cts = CreateRouteTimeout(cancellationToken, options.CurrentValue.MutationAndQuoteRouteTimeoutMs);
            var auth = await authenticator.AuthenticateAsync(context, channel, requireCsrf: true, cts.Token);
            if (auth.IsFailure)
            {
                return results.Failure(context, auth.Error!, channel, noStore: true);
            }

            if (!TryParseUuid(order_id, "order_id", out var orderId, out var parseError))
            {
                return results.Failure(context, parseError!, channel, noStore: true);
            }

            var outcome = await facade.CancelOrderAsync(auth.Value!.SubjectToken, orderId, tenantId: null, cts.Token);
            return outcome.IsSuccess
                ? results.Ok(context, outcome.Value!, noStore: true)
                : results.Failure(context, outcome.Error!, channel, noStore: true);
        }).WithName($"{namePrefix}CancelOrder");

        return group;
    }

    private static CancellationTokenSource CreateRouteTimeout(CancellationToken requestAborted, int timeoutMs)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        cts.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(50, timeoutMs)));
        return cts;
    }

    private static bool TryParseUuid(string? raw, string fieldName, out Guid parsed, out BffError? error)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Guid.TryParse(raw.Trim(), out parsed) || parsed == Guid.Empty)
        {
            parsed = Guid.Empty;
            error = BffErrors.InvalidQuery(
                $"Параметр {fieldName} должен быть корректным UUID.",
                [new BffErrorDetail(fieldName, "invalid_uuid", "Ожидается непустой UUID.")]);
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryParseCatalogListQuery(
        IQueryCollection query,
        out CatalogListQueryDto? dto,
        out BffError? error)
    {
        dto = null;
        var details = new List<BffErrorDetail>();

        var limit = ParseOptionalInt(query, "limit", defaultValue: 20, details);
        var minPrice = ParseOptionalLong(query, "min_price_minor", details);
        var maxPrice = ParseOptionalLong(query, "max_price_minor", details);
        var onlyInStock = ParseOptionalBool(query, "only_in_stock", defaultValue: false, details);

        if (details.Count > 0)
        {
            error = BffErrors.InvalidQuery("Некорректные параметры запроса витрины.", details);
            return false;
        }

        var category = NullIfEmpty(query["category"].ToString());
        var after = NullIfEmpty(query["after"].ToString());
        var sort = NullIfEmpty(query["sort"].ToString()) ?? "newest";

        dto = new CatalogListQueryDto(limit, category, minPrice, maxPrice, after, sort, onlyInStock);
        error = null;
        return true;
    }

    private static bool TryParseSearchQuery(
        IQueryCollection query,
        out CatalogSearchQueryDto? dto,
        out BffError? error)
    {
        dto = null;
        var details = new List<BffErrorDetail>();

        var limit = ParseOptionalInt(query, "limit", defaultValue: 20, details);
        var minPrice = ParseOptionalLong(query, "min_price_minor", details);
        var maxPrice = ParseOptionalLong(query, "max_price_minor", details);

        if (details.Count > 0)
        {
            error = BffErrors.InvalidQuery("Некорректные параметры поиска.", details);
            return false;
        }

        var q = query["q"].ToString();
        var category = NullIfEmpty(query["category"].ToString());
        var after = NullIfEmpty(query["after"].ToString());
        var sort = NullIfEmpty(query["sort"].ToString()) ?? "relevance";

        dto = new CatalogSearchQueryDto(q, limit, category, minPrice, maxPrice, after, sort);
        error = null;
        return true;
    }

    private static int ParseOptionalInt(
        IQueryCollection query,
        string name,
        int defaultValue,
        List<BffErrorDetail> details)
    {
        var raw = query[name].ToString().Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return defaultValue;
        }

        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        details.Add(new BffErrorDetail(name, "invalid_integer", $"Параметр {name} должен быть целым числом."));
        return defaultValue;
    }

    private static long? ParseOptionalLong(
        IQueryCollection query,
        string name,
        List<BffErrorDetail> details)
    {
        var raw = query[name].ToString().Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        details.Add(new BffErrorDetail(name, "invalid_integer", $"Параметр {name} должен быть целым числом."));
        return null;
    }

    private static bool ParseOptionalBool(
        IQueryCollection query,
        string name,
        bool defaultValue,
        List<BffErrorDetail> details)
    {
        var raw = query[name].ToString().Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return defaultValue;
        }

        if (bool.TryParse(raw, out var parsed))
        {
            return parsed;
        }

        details.Add(new BffErrorDetail(name, "invalid_boolean", $"Параметр {name} должен быть true или false."));
        return defaultValue;
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record AddCartLineBody(string? ProductId, int? Quantity);

    private sealed record UpdateCartLineBody(int? Quantity);

    private sealed record CheckoutMoneyBody(long? AmountMinor, string? Currency);

    private sealed record CheckoutBody(
        string? CartVersion,
        CheckoutMoneyBody? ExpectedTotal,
        string? PaymentMethodToken);
}
