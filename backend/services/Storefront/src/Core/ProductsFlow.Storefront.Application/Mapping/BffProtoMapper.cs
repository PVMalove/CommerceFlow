using System.Globalization;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Application.Dtos;
using ProductsFlow.Storefront.Application.Errors;
using ProductsFlow.Catalog.Contracts.Grpc;
using ProductsFlow.Contracts.Grpc.Common;
using ProductsFlow.Identity.Contracts.Grpc;
using ProductsFlow.Order.Contracts.Grpc;
using ProtoOrder = ProductsFlow.Order.Contracts.Grpc.Order;

namespace ProductsFlow.Storefront.Application.Mapping;

/// <summary>
/// Детерминированный проектор protobuf-ответов внутренних gRPC-сервисов (<c>Catalog</c>, <c>Identity</c>, <c>Order</c>)
/// в публичные JSON DTO BFF с проверками целостности контракта (<c>bff-spec.md</c> §8).
/// </summary>
public static class BffProtoMapper
{
    private const long MaxSafeJsInteger = 9_007_199_254_740_991;
    private const string CurrencyRub = "RUB";

    /// <summary>
    /// Преобразует <see cref="Money"/> в <see cref="MoneyDto"/> с проверкой присутствия <c>amount_minor</c>, диапазона и валюты.
    /// </summary>
    public static BffOutcome<MoneyDto> MapMoney(Money? money)
    {
        if (money is null
            || !money.HasAmountMinor
            || money.AmountMinor < 0
            || money.AmountMinor > MaxSafeJsInteger
            || !string.Equals(money.Currency, CurrencyRub, StringComparison.Ordinal))
        {
            return BffOutcome<MoneyDto>.Failure(BffErrors.BadGateway("Внутренний сервис вернул некорректную денежную сумму."));
        }

        return BffOutcome<MoneyDto>.Success(new MoneyDto(money.AmountMinor, money.Currency));
    }

    /// <summary>
    /// Преобразует список карточек витрины <see cref="ListProductCardsResponse"/> в страницу <see cref="BffApiResponse{TData, TMeta}"/>.
    /// </summary>
    public static BffOutcome<BffApiResponse<IReadOnlyList<CatalogItemDto>, PageMetaDto>> MapCatalogList(
        ListProductCardsResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);

        var items = new List<CatalogItemDto>(response.Items.Count);
        foreach (var item in response.Items)
        {
            if (item.Product is null)
            {
                return BffOutcome<BffApiResponse<IReadOnlyList<CatalogItemDto>, PageMetaDto>>.Failure(
                    BffErrors.BadGateway("Внутренний сервис вернул пустую карточку товара."));
            }

            var price = MapMoney(item.Product.Price);
            if (price.IsFailure)
            {
                return BffOutcome<BffApiResponse<IReadOnlyList<CatalogItemDto>, PageMetaDto>>.Failure(price.Error!);
            }

            items.Add(new CatalogItemDto(
                item.Product.ProductId,
                item.Product.Name,
                item.Product.Category,
                price.Value!,
                item.Product.HasImageUrl ? item.Product.ImageUrl : null,
                item.InStock));
        }

        var nextCursor = response.HasNextCursor && !string.IsNullOrWhiteSpace(response.NextCursor)
            ? response.NextCursor
            : null;
        return BffOutcome<BffApiResponse<IReadOnlyList<CatalogItemDto>, PageMetaDto>>.Success(
            new BffApiResponse<IReadOnlyList<CatalogItemDto>, PageMetaDto>(items, new PageMetaDto(nextCursor)));
    }

    /// <summary>
    /// Преобразует детальную карточку товара <see cref="ProductCard"/> в <see cref="ProductDetailsDto"/>.
    /// </summary>
    public static BffOutcome<ProductDetailsDto> MapProductDetails(ProductCard card)
    {
        ArgumentNullException.ThrowIfNull(card);

        if (card.Item?.Product is null)
        {
            return BffOutcome<ProductDetailsDto>.Failure(
                BffErrors.BadGateway("Внутренний сервис вернул неполную карточку товара."));
        }

        var product = card.Item.Product;
        var price = MapMoney(product.Price);
        if (price.IsFailure)
        {
            return BffOutcome<ProductDetailsDto>.Failure(price.Error!);
        }

        return BffOutcome<ProductDetailsDto>.Success(new ProductDetailsDto(
            product.ProductId,
            product.Name,
            product.Category,
            price.Value!,
            product.HasImageUrl ? product.ImageUrl : null,
            card.Item.InStock,
            card.Description));
    }

    /// <summary>
    /// Преобразует выдачу поиска <see cref="SearchProductsResponse"/> в страницу <see cref="SearchItemDto"/>.
    /// </summary>
    public static BffOutcome<BffApiResponse<IReadOnlyList<SearchItemDto>, PageMetaDto>> MapSearchResults(
        SearchProductsResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);

        var items = new List<SearchItemDto>(response.Items.Count);
        foreach (var item in response.Items)
        {
            var price = MapMoney(item.Price);
            if (price.IsFailure)
            {
                return BffOutcome<BffApiResponse<IReadOnlyList<SearchItemDto>, PageMetaDto>>.Failure(price.Error!);
            }

            items.Add(new SearchItemDto(
                item.ProductId,
                item.Name,
                item.Category,
                price.Value!,
                item.HasImageUrl ? item.ImageUrl : null));
        }

        var nextCursor = response.HasNextCursor && !string.IsNullOrWhiteSpace(response.NextCursor)
            ? response.NextCursor
            : null;
        return BffOutcome<BffApiResponse<IReadOnlyList<SearchItemDto>, PageMetaDto>>.Success(
            new BffApiResponse<IReadOnlyList<SearchItemDto>, PageMetaDto>(items, new PageMetaDto(nextCursor)));
    }

    /// <summary>
    /// Преобразует профиль <see cref="UserProfile"/> в <see cref="ProfileDto"/>.
    /// </summary>
    public static BffOutcome<ProfileDto> MapProfile(UserProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (string.IsNullOrWhiteSpace(profile.UserId) || string.IsNullOrWhiteSpace(profile.Role))
        {
            return BffOutcome<ProfileDto>.Failure(BffErrors.BadGateway("Внутренний сервис вернул неполный профиль."));
        }

        return BffOutcome<ProfileDto>.Success(new ProfileDto(profile.UserId, profile.Role, profile.IsActive));
    }

    /// <summary>
    /// Преобразует <see cref="Cart"/> в <see cref="CartDto"/> (для мутаций корзины без обогащения).
    /// </summary>
    public static BffOutcome<CartDto> MapCart(Cart cart)
    {
        ArgumentNullException.ThrowIfNull(cart);

        var cartId = cart.HasCartId && !string.IsNullOrWhiteSpace(cart.CartId) ? cart.CartId : null;
        var cartVersion = cart.HasCartVersion && !string.IsNullOrWhiteSpace(cart.CartVersion) ? cart.CartVersion : null;

        if ((cartId is null) != (cartVersion is null))
        {
            return BffOutcome<CartDto>.Failure(BffErrors.BadGateway("Внутренний сервис вернул несогласованные идентификаторы корзины."));
        }

        var lines = new CartLineDto[cart.Lines.Count];
        for (var i = 0; i < cart.Lines.Count; i++)
        {
            var line = cart.Lines[i];
            lines[i] = new CartLineDto(
                line.LineId,
                line.ProductId,
                line.Quantity,
                line.Locked,
                line.HasUnavailableReason ? line.UnavailableReason : null);
        }

        return BffOutcome<CartDto>.Success(new CartDto(cartId, cartVersion, cart.HasLockedLines, lines));
    }

    /// <summary>
    /// Преобразует <see cref="Cart"/> в ответ чтения корзины с опциональным обогащением данными Catalog.
    /// </summary>
    public static BffOutcome<BffApiResponse<CartReadDto, CartReadMetaDto>> MapCartRead(
        Cart cart,
        bool enrichmentEnabled,
        IReadOnlyDictionary<string, CartProductDto>? enrichedProducts,
        bool enrichmentUnavailable)
    {
        var baseCart = MapCart(cart);
        if (baseCart.IsFailure)
        {
            return BffOutcome<BffApiResponse<CartReadDto, CartReadMetaDto>>.Failure(baseCart.Error!);
        }

        var value = baseCart.Value!;
        var lines = new object[value.Lines.Count];
        for (var i = 0; i < value.Lines.Count; i++)
        {
            var line = value.Lines[i];
            if (!enrichmentEnabled)
            {
                lines[i] = line;
            }
            else
            {
                CartProductDto? product = null;
                if (enrichedProducts is not null && enrichedProducts.TryGetValue(line.ProductId, out var found))
                {
                    product = found;
                }

                lines[i] = new CartReadLineDto(
                    line.LineId,
                    line.ProductId,
                    line.Quantity,
                    line.Locked,
                    line.UnavailableReason,
                    product);
            }
        }

        var meta = enrichmentEnabled && enrichmentUnavailable
            ? new CartReadMetaDto("unavailable")
            : new CartReadMetaDto();

        return BffOutcome<BffApiResponse<CartReadDto, CartReadMetaDto>>.Success(
            new BffApiResponse<CartReadDto, CartReadMetaDto>(
                new CartReadDto(value.CartId, value.CartVersion, value.HasLockedLines, lines),
                meta));
    }

    /// <summary>
    /// Преобразует <see cref="CheckoutQuote"/> в <see cref="CheckoutQuoteDto"/>.
    /// </summary>
    public static BffOutcome<CheckoutQuoteDto> MapCheckoutQuote(CheckoutQuote quote)
    {
        ArgumentNullException.ThrowIfNull(quote);

        if (string.IsNullOrWhiteSpace(quote.CartVersion))
        {
            return BffOutcome<CheckoutQuoteDto>.Failure(BffErrors.BadGateway("Внутренний сервис не вернул cart_version в котировке."));
        }

        var total = MapMoney(quote.Total);
        if (total.IsFailure)
        {
            return BffOutcome<CheckoutQuoteDto>.Failure(total.Error!);
        }

        return BffOutcome<CheckoutQuoteDto>.Success(new CheckoutQuoteDto(quote.CartVersion, total.Value!));
    }

    /// <summary>
    /// Преобразует <see cref="ProtoOrder"/> в <see cref="OrderDto"/>.
    /// <see cref="OrderStatus.Unspecified"/> (0) трактуется как ошибка контракта апстрима (<c>502 bad_gateway</c>),
    /// а любое неизвестное ненулевое значение <c>OrderStatus</c> отображается в <c>"unknown"</c>.
    /// </summary>
    public static BffOutcome<OrderDto> MapOrder(ProtoOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);

        if (order.Status == OrderStatus.Unspecified)
        {
            return BffOutcome<OrderDto>.Failure(BffErrors.BadGateway("Внутренний сервис вернул ORDER_STATUS_UNSPECIFIED."));
        }

        if (string.IsNullOrWhiteSpace(order.OrderId) || order.CreatedAt is null)
        {
            return BffOutcome<OrderDto>.Failure(BffErrors.BadGateway("Внутренний сервис вернул неполный объект заказа."));
        }

        var total = MapMoney(order.Total);
        if (total.IsFailure)
        {
            return BffOutcome<OrderDto>.Failure(total.Error!);
        }

        var lines = new List<OrderLineDto>(order.Lines.Count);
        foreach (var line in order.Lines)
        {
            var unitPrice = MapMoney(line.UnitPrice);
            if (unitPrice.IsFailure)
            {
                return BffOutcome<OrderDto>.Failure(unitPrice.Error!);
            }

            lines.Add(new OrderLineDto(
                line.LineId,
                line.ProductId,
                line.Quantity,
                unitPrice.Value!));
        }

        var statusString = order.Status switch
        {
            OrderStatus.Pending => "pending",
            OrderStatus.Completed => "completed",
            OrderStatus.Cancelled => "cancelled",
            OrderStatus.Expired => "expired",
            OrderStatus.Failed => "failed",
            _ => "unknown"
        };

        var createdAtUtc = order.CreatedAt.ToDateTimeOffset().ToUniversalTime()
            .ToString("O", CultureInfo.InvariantCulture);

        return BffOutcome<OrderDto>.Success(new OrderDto(
            order.OrderId,
            statusString,
            createdAtUtc,
            total.Value!,
            order.HasFailureCode ? order.FailureCode : null,
            lines));
    }
}
