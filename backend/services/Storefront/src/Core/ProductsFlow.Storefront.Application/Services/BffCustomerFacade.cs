using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Grpc.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Application.Dtos;
using ProductsFlow.Storefront.Application.Errors;
using ProductsFlow.Storefront.Application.Mapping;
using ProductsFlow.Catalog.Contracts.Grpc;
using ProductsFlow.Contracts.Grpc.Common;
using ProductsFlow.Order.Contracts.Grpc;
using OrderGetCheckoutQuoteRequest = ProductsFlow.Order.Contracts.Grpc.GetCheckoutQuoteRequest;

namespace ProductsFlow.Storefront.Application.Services;

/// <summary>
/// Прикладной фасад клиентских операций BFF (витрина, поиск, профиль, корзина с опциональным обогащением,
/// котировка, оформление заказа, восстановление результата, просмотр и отмена заказа).
/// </summary>
public sealed class BffCustomerFacade(
    IBffCatalogClient catalogClient,
    IBffOrderClient orderClient,
    IBffIdentityClient identityClient,
    IBffTokenExchangeClient tokenExchangeClient,
    IBffPublicCache publicCache,
    IOptionsMonitor<BffApplicationOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<BffCustomerFacade> logger)
{
    private const int MinLimit = 1;
    private const int MaxLimit = 50;
    private const int MaxSearchQueryLength = 128;
    private const long MaxSafeJsInteger = 9_007_199_254_740_991;
    private const string CurrencyRub = "RUB";

    /// <summary>
    /// Возвращает страницу витрины товаров (с публичным fail-open кэшем Redis и проверкой срока подписанных URL).
    /// </summary>
    public async Task<BffOutcome<BffApiResponse<IReadOnlyList<CatalogItemDto>, PageMetaDto>>> ListProductsAsync(
        CatalogListQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = ValidateCatalogListQuery(query, out var protoSort);
        if (validation is not null)
        {
            return BffOutcome<BffApiResponse<IReadOnlyList<CatalogItemDto>, PageMetaDto>>.Failure(validation);
        }

        var options = optionsMonitor.CurrentValue;
        var tenantId = ResolveTenantId(query.TenantId, options);
        var cacheKey = BuildHashKey(
            "bff:pub:catalog:list:v1",
            $"{tenantId}|{query.Limit}|{query.Category ?? string.Empty}|{query.MinPriceMinor}|{query.MaxPriceMinor}|{query.After ?? string.Empty}|{query.Sort}|{query.OnlyInStock}");

        return await publicCache.GetOrCreateAsync(
            cacheKey,
            async innerToken =>
            {
                var request = new ListProductCardsRequest
                {
                    Limit = (uint)query.Limit,
                    Sort = protoSort,
                    OnlyInStock = query.OnlyInStock
                };
                if (!string.IsNullOrWhiteSpace(query.Category))
                {
                    request.Category = query.Category.Trim();
                }

                if (query.MinPriceMinor.HasValue)
                {
                    request.MinPriceMinor = query.MinPriceMinor.Value;
                }

                if (query.MaxPriceMinor.HasValue)
                {
                    request.MaxPriceMinor = query.MaxPriceMinor.Value;
                }

                if (!string.IsNullOrWhiteSpace(query.After))
                {
                    request.After = query.After.Trim();
                }

                try
                {
                    var response = await catalogClient.ListProductCardsAsync(request, tenantId, innerToken);
                    var mapped = BffProtoMapper.MapCatalogList(response);
                    if (mapped.IsFailure)
                    {
                        return (mapped, null);
                    }

                    var ttl = ComputeSafeCacheTtl(
                        TimeSpan.FromSeconds(Math.Max(1, options.CatalogCacheTtlSeconds)),
                        mapped.Value!.Data.Select(item => item.ImageUrl),
                        options);
                    return (mapped, ttl);
                }
                catch (RpcException ex)
                {
                    return (BffOutcome<BffApiResponse<IReadOnlyList<CatalogItemDto>, PageMetaDto>>.Failure(
                        BffGrpcErrorTranslator.Translate(ex, isBodyRequest: false)), null);
                }
            },
            cancellationToken);
    }

    /// <summary>
    /// Возвращает детальную карточку товара по UUID (с публичным fail-open кэшем Redis).
    /// </summary>
    public async Task<BffOutcome<ProductDetailsDto>> GetProductAsync(
        Guid productId,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        if (productId == Guid.Empty)
        {
            return BffOutcome<ProductDetailsDto>.Failure(BffErrors.InvalidQuery(
                "Некорректный идентификатор товара.",
                [new BffErrorDetail("product_id", "invalid_uuid", "Ожидается корректный UUID.")]));
        }

        var options = optionsMonitor.CurrentValue;
        var resolvedTenant = ResolveTenantId(tenantId, options);
        var cacheKey = BuildHashKey("bff:pub:catalog:card:v1", $"{resolvedTenant}|{productId:D}");

        return await publicCache.GetOrCreateAsync(
            cacheKey,
            async innerToken =>
            {
                try
                {
                    var response = await catalogClient.GetProductCardAsync(
                        new GetProductCardRequest { ProductId = productId.ToString("D") },
                        resolvedTenant,
                        innerToken);
                    var mapped = BffProtoMapper.MapProductDetails(response);
                    if (mapped.IsFailure)
                    {
                        return (mapped, null);
                    }

                    var ttl = ComputeSafeCacheTtl(
                        TimeSpan.FromSeconds(Math.Max(1, options.CatalogCacheTtlSeconds)),
                        [mapped.Value!.ImageUrl],
                        options);
                    return (mapped, ttl);
                }
                catch (RpcException ex)
                {
                    return (BffOutcome<ProductDetailsDto>.Failure(
                        BffGrpcErrorTranslator.Translate(ex, isBodyRequest: false)), null);
                }
            },
            cancellationToken);
    }

    /// <summary>
    /// Выполняет поиск товаров; кэшируется только первая страница (<c>after</c> пуст) на короткий TTL.
    /// </summary>
    public async Task<BffOutcome<BffApiResponse<IReadOnlyList<SearchItemDto>, PageMetaDto>>> SearchProductsAsync(
        CatalogSearchQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = ValidateSearchQuery(query, out var normalizedText, out var protoSort);
        if (validation is not null)
        {
            return BffOutcome<BffApiResponse<IReadOnlyList<SearchItemDto>, PageMetaDto>>.Failure(validation);
        }

        var options = optionsMonitor.CurrentValue;
        var tenantId = ResolveTenantId(query.TenantId, options);

        async Task<(BffOutcome<BffApiResponse<IReadOnlyList<SearchItemDto>, PageMetaDto>> Outcome, TimeSpan? Ttl)> ExecuteSearchAsync(
            CancellationToken innerToken)
        {
            var request = new SearchProductsRequest
            {
                Query = normalizedText,
                Limit = (uint)query.Limit,
                Sort = protoSort
            };
            if (!string.IsNullOrWhiteSpace(query.Category))
            {
                request.Category = query.Category.Trim();
            }

            if (query.MinPriceMinor.HasValue)
            {
                request.MinPriceMinor = query.MinPriceMinor.Value;
            }

            if (query.MaxPriceMinor.HasValue)
            {
                request.MaxPriceMinor = query.MaxPriceMinor.Value;
            }

            if (!string.IsNullOrWhiteSpace(query.After))
            {
                request.After = query.After.Trim();
            }

            try
            {
                var response = await catalogClient.SearchProductsAsync(request, tenantId, innerToken);
                var mapped = BffProtoMapper.MapSearchResults(response);
                if (mapped.IsFailure)
                {
                    return (mapped, null);
                }

                var ttl = string.IsNullOrWhiteSpace(query.After)
                    ? ComputeSafeCacheTtl(
                        TimeSpan.FromSeconds(Math.Max(1, options.SearchCacheTtlSeconds)),
                        mapped.Value!.Data.Select(item => item.ImageUrl),
                        options)
                    : null;
                return (mapped, ttl);
            }
            catch (RpcException ex)
            {
                return (BffOutcome<BffApiResponse<IReadOnlyList<SearchItemDto>, PageMetaDto>>.Failure(
                    BffGrpcErrorTranslator.Translate(ex, isBodyRequest: false)), null);
            }
        }

        // Кэшируем только первую страницу поиска.
        if (string.IsNullOrWhiteSpace(query.After))
        {
            var cacheKey = BuildHashKey(
                "bff:pub:catalog:search:v1",
                $"{tenantId}|{normalizedText.ToLowerInvariant()}|{query.Limit}|{query.Category ?? string.Empty}|{query.MinPriceMinor}|{query.MaxPriceMinor}|{query.Sort}");
            return await publicCache.GetOrCreateAsync(cacheKey, ExecuteSearchAsync, cancellationToken);
        }

        var (outcome, _) = await ExecuteSearchAsync(cancellationToken);
        return outcome;
    }

    /// <summary>
    /// Возвращает минимальный профиль текущего покупателя через Token Exchange V2 → <c>IdentityProfileService</c>.
    /// </summary>
    public async Task<BffOutcome<ProfileDto>> GetProfileAsync(
        string subjectToken,
        CancellationToken cancellationToken)
    {
        var options = optionsMonitor.CurrentValue;
        var delegated = await tokenExchangeClient.ExchangeAsync(
            subjectToken,
            options.IdentityProfileAudience,
            options.IdentityProfileScope,
            cancellationToken);
        if (delegated.IsFailure)
        {
            return BffOutcome<ProfileDto>.Failure(delegated.Error!);
        }

        try
        {
            var profile = await identityClient.GetCurrentUserProfileAsync(delegated.Value!.AccessToken, cancellationToken);
            return BffProtoMapper.MapProfile(profile);
        }
        catch (RpcException ex)
        {
            return BffOutcome<ProfileDto>.Failure(BffGrpcErrorTranslator.Translate(ex, isBodyRequest: false));
        }
    }

    /// <summary>
    /// Возвращает корзину покупателя и при включённом обогащении подмешивает краткие данные товаров из Catalog
    /// с деградацией (<c>product: null</c>, <c>meta.product_details_status = "unavailable"</c>) при сбое Catalog.
    /// </summary>
    public async Task<BffOutcome<BffApiResponse<CartReadDto, CartReadMetaDto>>> GetCartAsync(
        string subjectToken,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        var options = optionsMonitor.CurrentValue;
        var resolvedTenant = ResolveTenantId(tenantId, options);
        var delegated = await ExchangeForOrderAsync(subjectToken, options, cancellationToken);
        if (delegated.IsFailure)
        {
            return BffOutcome<BffApiResponse<CartReadDto, CartReadMetaDto>>.Failure(delegated.Error!);
        }

        Cart cart;
        try
        {
            cart = await orderClient.GetCartAsync(delegated.Value!.AccessToken, resolvedTenant, cancellationToken);
        }
        catch (RpcException ex)
        {
            return BffOutcome<BffApiResponse<CartReadDto, CartReadMetaDto>>.Failure(
                BffGrpcErrorTranslator.Translate(ex, isBodyRequest: false));
        }

        if (!options.EnableCartEnrichment)
        {
            return BffProtoMapper.MapCartRead(cart, enrichmentEnabled: false, enrichedProducts: null, enrichmentUnavailable: false);
        }

        if (cart.Lines.Count == 0)
        {
            return BffProtoMapper.MapCartRead(cart, enrichmentEnabled: true, enrichedProducts: null, enrichmentUnavailable: false);
        }

        var distinctProductIds = cart.Lines
            .Select(line => line.ProductId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        try
        {
            var batchRequest = new BatchGetCartProductsRequest();
            batchRequest.ProductIds.AddRange(distinctProductIds);

            var batch = await catalogClient.BatchGetCartProductsAsync(batchRequest, resolvedTenant, cancellationToken);
            var map = new Dictionary<string, CartProductDto>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in batch.Items)
            {
                map[item.ProductId] = new CartProductDto(
                    item.Name,
                    item.HasImageUrl ? item.ImageUrl : null);
            }

            return BffProtoMapper.MapCartRead(cart, enrichmentEnabled: true, enrichedProducts: map, enrichmentUnavailable: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Cart product enrichment from Catalog degraded; returning cart without product details.");
            return BffProtoMapper.MapCartRead(cart, enrichmentEnabled: true, enrichedProducts: null, enrichmentUnavailable: true);
        }
    }

    /// <summary>Добавляет товар в серверную корзину.</summary>
    public async Task<BffOutcome<CartDto>> AddCartLineAsync(
        string subjectToken,
        Guid productId,
        int quantity,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        if (productId == Guid.Empty || quantity <= 0)
        {
            var details = new List<BffErrorDetail>(2);
            if (productId == Guid.Empty)
            {
                details.Add(new BffErrorDetail("product_id", "invalid_uuid", "Ожидается корректный UUID товара."));
            }

            if (quantity <= 0)
            {
                details.Add(new BffErrorDetail("quantity", "invalid_quantity", "Количество должно быть больше нуля."));
            }

            return BffOutcome<CartDto>.Failure(BffErrors.InvalidBody("Проверьте данные позиции корзины.", details));
        }

        var options = optionsMonitor.CurrentValue;
        var delegated = await ExchangeForOrderAsync(subjectToken, options, cancellationToken);
        if (delegated.IsFailure)
        {
            return BffOutcome<CartDto>.Failure(delegated.Error!);
        }

        try
        {
            var cart = await orderClient.AddCartLineAsync(
                new AddCartLineRequest { ProductId = productId.ToString("D"), Quantity = quantity },
                delegated.Value!.AccessToken,
                ResolveTenantId(tenantId, options),
                cancellationToken);
            return BffProtoMapper.MapCart(cart);
        }
        catch (RpcException ex)
        {
            return BffOutcome<CartDto>.Failure(BffGrpcErrorTranslator.Translate(ex, isBodyRequest: true));
        }
    }

    /// <summary>Обновляет количество единиц товара в строке корзины.</summary>
    public async Task<BffOutcome<CartDto>> UpdateCartLineQuantityAsync(
        string subjectToken,
        Guid lineId,
        int quantity,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        if (lineId == Guid.Empty)
        {
            return BffOutcome<CartDto>.Failure(BffErrors.InvalidQuery(
                "Некорректный идентификатор строки корзины.",
                [new BffErrorDetail("line_id", "invalid_uuid", "Ожидается корректный UUID.")]));
        }

        if (quantity <= 0)
        {
            return BffOutcome<CartDto>.Failure(BffErrors.InvalidBody(
                "Количество должно быть положительным целым числом.",
                [new BffErrorDetail("quantity", "invalid_quantity", "Количество должно быть больше нуля.")]));
        }

        var options = optionsMonitor.CurrentValue;
        var delegated = await ExchangeForOrderAsync(subjectToken, options, cancellationToken);
        if (delegated.IsFailure)
        {
            return BffOutcome<CartDto>.Failure(delegated.Error!);
        }

        try
        {
            var cart = await orderClient.UpdateCartLineQuantityAsync(
                new UpdateCartLineQuantityRequest { LineId = lineId.ToString("D"), Quantity = quantity },
                delegated.Value!.AccessToken,
                ResolveTenantId(tenantId, options),
                cancellationToken);
            return BffProtoMapper.MapCart(cart);
        }
        catch (RpcException ex)
        {
            return BffOutcome<CartDto>.Failure(BffGrpcErrorTranslator.Translate(ex, isBodyRequest: true));
        }
    }

    /// <summary>Удаляет свободную строку корзины.</summary>
    public async Task<BffOutcome<bool>> RemoveCartLineAsync(
        string subjectToken,
        Guid lineId,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        if (lineId == Guid.Empty)
        {
            return BffOutcome<bool>.Failure(BffErrors.InvalidQuery(
                "Некорректный идентификатор строки корзины.",
                [new BffErrorDetail("line_id", "invalid_uuid", "Ожидается корректный UUID.")]));
        }

        var options = optionsMonitor.CurrentValue;
        var delegated = await ExchangeForOrderAsync(subjectToken, options, cancellationToken);
        if (delegated.IsFailure)
        {
            return BffOutcome<bool>.Failure(delegated.Error!);
        }

        try
        {
            await orderClient.RemoveCartLineAsync(
                new RemoveCartLineRequest { LineId = lineId.ToString("D") },
                delegated.Value!.AccessToken,
                ResolveTenantId(tenantId, options),
                cancellationToken);
            return BffOutcome<bool>.Success(true);
        }
        catch (RpcException ex)
        {
            return BffOutcome<bool>.Failure(BffGrpcErrorTranslator.Translate(ex, isBodyRequest: false));
        }
    }

    /// <summary>Запрашивает авторитетную котировку корзины для подтверждения суммы перед checkout.</summary>
    public async Task<BffOutcome<CheckoutQuoteDto>> GetCheckoutQuoteAsync(
        string subjectToken,
        Guid cartVersion,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        if (cartVersion == Guid.Empty)
        {
            return BffOutcome<CheckoutQuoteDto>.Failure(BffErrors.InvalidQuery(
                "Требуется корректный UUID параметра cart_version.",
                [new BffErrorDetail("cart_version", "invalid_uuid", "Ожидается непустой UUID.")]));
        }

        var options = optionsMonitor.CurrentValue;
        var delegated = await ExchangeForOrderAsync(subjectToken, options, cancellationToken);
        if (delegated.IsFailure)
        {
            return BffOutcome<CheckoutQuoteDto>.Failure(delegated.Error!);
        }

        try
        {
            var quote = await orderClient.GetCheckoutQuoteAsync(
                new OrderGetCheckoutQuoteRequest { CartVersion = cartVersion.ToString("D") },
                delegated.Value!.AccessToken,
                ResolveTenantId(tenantId, options),
                cancellationToken);
            return BffProtoMapper.MapCheckoutQuote(quote);
        }
        catch (RpcException ex)
        {
            return BffOutcome<CheckoutQuoteDto>.Failure(BffGrpcErrorTranslator.Translate(ex, isBodyRequest: false));
        }
    }

    /// <summary>Оформляет заказ по подтверждённой версии корзины, сумме и UUID ключа идемпотентности.</summary>
    public async Task<BffOutcome<CheckoutResultDto>> CheckoutAsync(
        string subjectToken,
        CheckoutInputDto input,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (input.IdempotencyKey == Guid.Empty)
        {
            return BffOutcome<CheckoutResultDto>.Failure(BffErrors.InvalidQuery(
                "Заголовок Idempotency-Key должен быть корректным UUID.",
                [new BffErrorDetail("idempotency_key", "invalid_uuid", "Ожидается непустой UUID.")]));
        }

        var bodyDetails = new List<BffErrorDetail>(3);
        if (input.CartVersion == Guid.Empty)
        {
            bodyDetails.Add(new BffErrorDetail("cart_version", "invalid_uuid", "Ожидается непустой UUID версии корзины."));
        }

        if (input.ExpectedTotalMinor <= 0 || input.ExpectedTotalMinor > MaxSafeJsInteger)
        {
            bodyDetails.Add(new BffErrorDetail("expected_total.amount_minor", "invalid_money", "Сумма должна быть положительным целым числом в копейках."));
        }

        if (!string.Equals(input.ExpectedCurrency?.Trim(), CurrencyRub, StringComparison.Ordinal))
        {
            bodyDetails.Add(new BffErrorDetail("expected_total.currency", "invalid_currency", "Поддерживается только валюта RUB."));
        }

        if (string.IsNullOrWhiteSpace(input.PaymentMethodToken))
        {
            bodyDetails.Add(new BffErrorDetail("payment_method_token", "required", "Требуется токен метода оплаты."));
        }

        if (bodyDetails.Count > 0)
        {
            return BffOutcome<CheckoutResultDto>.Failure(BffErrors.InvalidBody("Проверьте поля оформления заказа.", bodyDetails));
        }

        var options = optionsMonitor.CurrentValue;
        var delegated = await ExchangeForOrderAsync(subjectToken, options, cancellationToken);
        if (delegated.IsFailure)
        {
            return BffOutcome<CheckoutResultDto>.Failure(delegated.Error!);
        }

        try
        {
            var response = await orderClient.CheckoutAsync(
                new CheckoutRequest
                {
                    IdempotencyKey = input.IdempotencyKey.ToString("D"),
                    CartVersion = input.CartVersion.ToString("D"),
                    ExpectedTotal = new Money
                    {
                        AmountMinor = input.ExpectedTotalMinor,
                        Currency = CurrencyRub
                    },
                    PaymentMethodToken = input.PaymentMethodToken
                },
                delegated.Value!.AccessToken,
                ResolveTenantId(tenantId, options),
                cancellationToken);

            var order = BffProtoMapper.MapOrder(response.Order);
            return order.IsSuccess
                ? BffOutcome<CheckoutResultDto>.Success(new CheckoutResultDto(order.Value!, response.Replayed))
                : BffOutcome<CheckoutResultDto>.Failure(order.Error!);
        }
        catch (RpcException ex)
        {
            return BffOutcome<CheckoutResultDto>.Failure(BffGrpcErrorTranslator.Translate(ex, isBodyRequest: true));
        }
    }

    /// <summary>Восстанавливает зафиксированный результат checkout по UUID ключа идемпотентности.</summary>
    public async Task<BffOutcome<OrderDto>> GetCheckoutResultAsync(
        string subjectToken,
        Guid idempotencyKey,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        if (idempotencyKey == Guid.Empty)
        {
            return BffOutcome<OrderDto>.Failure(BffErrors.InvalidQuery(
                "Заголовок Idempotency-Key должен быть корректным UUID.",
                [new BffErrorDetail("idempotency_key", "invalid_uuid", "Ожидается непустой UUID.")]));
        }

        var options = optionsMonitor.CurrentValue;
        var delegated = await ExchangeForOrderAsync(subjectToken, options, cancellationToken);
        if (delegated.IsFailure)
        {
            return BffOutcome<OrderDto>.Failure(delegated.Error!);
        }

        try
        {
            var order = await orderClient.GetCheckoutResultAsync(
                new GetCheckoutResultRequest { IdempotencyKey = idempotencyKey.ToString("D") },
                delegated.Value!.AccessToken,
                ResolveTenantId(tenantId, options),
                cancellationToken);
            return BffProtoMapper.MapOrder(order);
        }
        catch (RpcException ex)
        {
            return BffOutcome<OrderDto>.Failure(BffGrpcErrorTranslator.Translate(ex, isBodyRequest: false));
        }
    }

    /// <summary>Возвращает детали заказа по UUID.</summary>
    public async Task<BffOutcome<OrderDto>> GetOrderAsync(
        string subjectToken,
        Guid orderId,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        if (orderId == Guid.Empty)
        {
            return BffOutcome<OrderDto>.Failure(BffErrors.InvalidQuery(
                "Некорректный идентификатор заказа.",
                [new BffErrorDetail("order_id", "invalid_uuid", "Ожидается корректный UUID.")]));
        }

        var options = optionsMonitor.CurrentValue;
        var delegated = await ExchangeForOrderAsync(subjectToken, options, cancellationToken);
        if (delegated.IsFailure)
        {
            return BffOutcome<OrderDto>.Failure(delegated.Error!);
        }

        try
        {
            var order = await orderClient.GetOrderAsync(
                new GetOrderRequest { OrderId = orderId.ToString("D") },
                delegated.Value!.AccessToken,
                ResolveTenantId(tenantId, options),
                cancellationToken);
            return BffProtoMapper.MapOrder(order);
        }
        catch (RpcException ex)
        {
            return BffOutcome<OrderDto>.Failure(BffGrpcErrorTranslator.Translate(ex, isBodyRequest: false));
        }
    }

    /// <summary>Отменяет заказ по UUID.</summary>
    public async Task<BffOutcome<OrderDto>> CancelOrderAsync(
        string subjectToken,
        Guid orderId,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        if (orderId == Guid.Empty)
        {
            return BffOutcome<OrderDto>.Failure(BffErrors.InvalidQuery(
                "Некорректный идентификатор заказа.",
                [new BffErrorDetail("order_id", "invalid_uuid", "Ожидается корректный UUID.")]));
        }

        var options = optionsMonitor.CurrentValue;
        var delegated = await ExchangeForOrderAsync(subjectToken, options, cancellationToken);
        if (delegated.IsFailure)
        {
            return BffOutcome<OrderDto>.Failure(delegated.Error!);
        }

        try
        {
            var order = await orderClient.CancelOrderAsync(
                new CancelOrderRequest { OrderId = orderId.ToString("D") },
                delegated.Value!.AccessToken,
                ResolveTenantId(tenantId, options),
                cancellationToken);
            return BffProtoMapper.MapOrder(order);
        }
        catch (RpcException ex)
        {
            return BffOutcome<OrderDto>.Failure(BffGrpcErrorTranslator.Translate(ex, isBodyRequest: false));
        }
    }

    private Task<BffOutcome<BffTokenExchangeResult>> ExchangeForOrderAsync(
        string subjectToken,
        BffApplicationOptions options,
        CancellationToken cancellationToken) =>
        tokenExchangeClient.ExchangeAsync(subjectToken, options.OrderAudience, options.OrderScope, cancellationToken);

    private static string ResolveTenantId(string? tenantId, BffApplicationOptions options) =>
        string.IsNullOrWhiteSpace(tenantId) ? options.DefaultTenantId : tenantId.Trim();

    private static BffError? ValidateCatalogListQuery(CatalogListQueryDto query, out CatalogSort sort)
    {
        sort = CatalogSort.Newest;
        var details = new List<BffErrorDetail>();

        if (query.Limit is < MinLimit or > MaxLimit)
        {
            details.Add(new BffErrorDetail("limit", "invalid_range", "Размер страницы должен быть от 1 до 50."));
        }

        ValidatePriceRange(query.MinPriceMinor, query.MaxPriceMinor, details);

        switch ((query.Sort ?? "newest").Trim().ToLowerInvariant())
        {
            case "" or "newest":
                sort = CatalogSort.Newest;
                break;
            case "price_asc":
                sort = CatalogSort.PriceAsc;
                break;
            case "price_desc":
                sort = CatalogSort.PriceDesc;
                break;
            case "popular":
                sort = CatalogSort.Popular;
                break;
            default:
                details.Add(new BffErrorDetail("sort", "invalid_enum", "Допустимые значения sort: newest, price_asc, price_desc, popular."));
                break;
        }

        return details.Count > 0 ? BffErrors.InvalidQuery("Некорректные параметры запроса витрины.", details) : null;
    }

    private static BffError? ValidateSearchQuery(
        CatalogSearchQueryDto query,
        out string normalizedText,
        out SearchSort sort)
    {
        normalizedText = (query.Query ?? string.Empty).Trim();
        sort = SearchSort.Relevance;
        var details = new List<BffErrorDetail>();

        if (normalizedText.Length is 0 or > MaxSearchQueryLength)
        {
            details.Add(new BffErrorDetail("q", "invalid_length", "Поисковый запрос должен содержать от 1 до 128 символов."));
        }

        if (query.Limit is < MinLimit or > MaxLimit)
        {
            details.Add(new BffErrorDetail("limit", "invalid_range", "Размер страницы должен быть от 1 до 50."));
        }

        ValidatePriceRange(query.MinPriceMinor, query.MaxPriceMinor, details);

        switch ((query.Sort ?? "relevance").Trim().ToLowerInvariant())
        {
            case "" or "relevance":
                sort = SearchSort.Relevance;
                break;
            case "newest":
                sort = SearchSort.Newest;
                break;
            case "price_asc":
                sort = SearchSort.PriceAsc;
                break;
            case "price_desc":
                sort = SearchSort.PriceDesc;
                break;
            default:
                details.Add(new BffErrorDetail("sort", "invalid_enum", "Допустимые значения sort: relevance, newest, price_asc, price_desc."));
                break;
        }

        return details.Count > 0 ? BffErrors.InvalidQuery("Некорректные параметры поиска.", details) : null;
    }

    private static void ValidatePriceRange(long? minPriceMinor, long? maxPriceMinor, List<BffErrorDetail> details)
    {
        if (minPriceMinor.HasValue && (minPriceMinor.Value < 0 || minPriceMinor.Value > MaxSafeJsInteger))
        {
            details.Add(new BffErrorDetail("min_price_minor", "invalid_range", "Минимальная цена вне допустимого диапазона."));
        }

        if (maxPriceMinor.HasValue && (maxPriceMinor.Value < 0 || maxPriceMinor.Value > MaxSafeJsInteger))
        {
            details.Add(new BffErrorDetail("max_price_minor", "invalid_range", "Максимальная цена вне допустимого диапазона."));
        }

        if (minPriceMinor.HasValue && maxPriceMinor.HasValue && minPriceMinor.Value > maxPriceMinor.Value)
        {
            details.Add(new BffErrorDetail("min_price_minor", "invalid_price_range", "Минимальная цена не может превышать максимальную."));
        }
    }

    internal TimeSpan? ComputeSafeCacheTtl(
        TimeSpan baseTtl,
        IEnumerable<string?> imageUrls,
        BffApplicationOptions options)
    {
        if (baseTtl <= TimeSpan.Zero)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var safetyMargin = TimeSpan.FromSeconds(Math.Max(0, options.SignedImageUrlSafetyMarginSeconds));
        var maxAllowedTtl = baseTtl;

        foreach (var rawUrl in imageUrls)
        {
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                continue;
            }

            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Query))
            {
                continue;
            }

            var queryParams = ParseQuery(uri.Query);
            var isSigned = queryParams.ContainsKey("X-Amz-Signature")
                           || queryParams.ContainsKey("Signature")
                           || queryParams.ContainsKey("sig");
            if (!isSigned)
            {
                continue;
            }

            var expiresAt = TryExtractSignedUrlExpiry(queryParams);
            if (!expiresAt.HasValue)
            {
                // Не кэшируем ответ с подписанной ссылкой, срок жизни которой неизвестен (bff-spec §6.3).
                return null;
            }

            var remainingSafe = expiresAt.Value - now - safetyMargin;
            if (remainingSafe <= TimeSpan.Zero)
            {
                return null;
            }

            if (remainingSafe < maxAllowedTtl)
            {
                maxAllowedTtl = remainingSafe;
            }
        }

        if (options.CacheJitterPercent > 0)
        {
            var jitterFraction = Random.Shared.NextDouble() * (options.CacheJitterPercent / 100.0);
            var jittered = TimeSpan.FromMilliseconds(maxAllowedTtl.TotalMilliseconds * (1.0 - (jitterFraction * 0.5)));
            if (jittered >= TimeSpan.FromSeconds(1))
            {
                return jittered;
            }
        }

        return maxAllowedTtl;
    }

    private static DateTimeOffset? TryExtractSignedUrlExpiry(Dictionary<string, string> queryParams)
    {
        if (queryParams.TryGetValue("X-Amz-Date", out var amzDate)
            && queryParams.TryGetValue("X-Amz-Expires", out var amzExpires)
            && DateTimeOffset.TryParseExact(
                amzDate,
                "yyyyMMdd'T'HHmmss'Z'",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var signedAt)
            && long.TryParse(amzExpires, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expiresSeconds)
            && expiresSeconds > 0)
        {
            return signedAt.AddSeconds(expiresSeconds);
        }

        if (queryParams.TryGetValue("Expires", out var unixExpires)
            && long.TryParse(unixExpires, NumberStyles.Integer, CultureInfo.InvariantCulture, out var epochSeconds)
            && epochSeconds > 0)
        {
            return DateTimeOffset.FromUnixTimeSeconds(epochSeconds);
        }

        return null;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var span = query.TrimStart('?');
        foreach (var pair in span.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = Uri.UnescapeDataString(pair[..eq]);
            var val = Uri.UnescapeDataString(pair[(eq + 1)..]);
            map[key] = val;
        }

        return map;
    }

    private static string BuildHashKey(string prefix, string raw)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        return $"{prefix}:{hash}";
    }
}
