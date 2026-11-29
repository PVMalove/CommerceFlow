using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using ProductsFlow.Contracts.Grpc;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Cart.Commands;
using ProductsFlow.Order.Application.Cart.Queries;
using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Application.Orders.Commands;
using ProductsFlow.Order.Application.Orders.Queries;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Contracts.Grpc;
using ProductsFlow.Order.Host.Api.Authentication;
using DomainOrderStatus = ProductsFlow.Order.Domain.Enums.OrderStatus;
using ProtoCart = ProductsFlow.Order.Contracts.Grpc.Cart;
using ProtoCartLine = ProductsFlow.Order.Contracts.Grpc.CartLine;
using ProtoCheckoutQuote = ProductsFlow.Order.Contracts.Grpc.CheckoutQuote;
using ProtoCheckoutRequest = ProductsFlow.Order.Contracts.Grpc.CheckoutRequest;
using ProtoCheckoutResponse = ProductsFlow.Order.Contracts.Grpc.CheckoutResponse;
using ProtoMoney = ProductsFlow.Contracts.Grpc.Common.Money;
using ProtoOrder = ProductsFlow.Order.Contracts.Grpc.Order;
using ProtoOrderLine = ProductsFlow.Order.Contracts.Grpc.OrderLine;
using ProtoOrderStatus = ProductsFlow.Order.Contracts.Grpc.OrderStatus;

namespace ProductsFlow.Order.Host.Api.Grpc;

/// <summary>
/// Внутренний gRPC-сервис <c>productsflow.order.v1.OrderCustomerService</c> для BFF:
/// корзина с <c>cart_version</c>, котировка, строгий checkout v2, восстановление результата по ключу,
/// чтение и отмена заказа. Покупатель извлекается исключительно из проверенного Bearer JWT.
/// </summary>
[Authorize]
public sealed class OrderCustomerGrpcService(
    IQueryHandler<GetCartQuery, CartView> getCartHandler,
    ICommandHandler<AddCartLineCommand, CartView> addCartLineHandler,
    ICommandHandler<UpdateCartLineQuantityCommand, CartView> updateCartLineHandler,
    ICommandHandler<RemoveCartLineCommand> removeCartLineHandler,
    IQueryHandler<GetCheckoutQuoteQuery, CheckoutQuoteView> getCheckoutQuoteHandler,
    ICommandHandler<CheckoutVersionedCommand, CheckoutExecutionResult> checkoutHandler,
    IQueryHandler<GetCheckoutResultQuery, OrderView> getCheckoutResultHandler,
    IQueryHandler<GetOrderQuery, OrderView> getOrderHandler,
    ICommandHandler<CancelOrderCommand, OrderView> cancelOrderHandler)
    : OrderCustomerService.OrderCustomerServiceBase
{
    /// <summary>
    /// Домен ошибок <c>google.rpc.ErrorInfo.domain</c> для контракта Order Customer gRPC.
    /// </summary>
    public const string ErrorDomain = "productsflow.order.v1";

    private const string CurrencyRub = "RUB";
    private const string TenantHeaderName = "x-catalog-tenant";

    /// <inheritdoc />
    public override async Task<ProtoCart> GetCart(GetCartRequest request, ServerCallContext context)
    {
        var (actor, _) = ResolveActorOrThrow(context);
        var result = await getCartHandler.Handle(new GetCartQuery(actor), context.CancellationToken);
        return result.IsSuccess ? MapCart(result.Value) : throw TranslateError(result.Error);
    }

    /// <inheritdoc />
    public override async Task<ProtoCart> AddCartLine(AddCartLineRequest request, ServerCallContext context)
    {
        var (actor, _) = ResolveActorOrThrow(context);
        var productId = ParseRequiredGuid(request.ProductId, "product_id", "INVALID_PRODUCT_ID");
        var result = await addCartLineHandler.Handle(
            new AddCartLineCommand(actor, productId, request.Quantity),
            context.CancellationToken);
        return result.IsSuccess ? MapCart(result.Value) : throw TranslateError(result.Error);
    }

    /// <inheritdoc />
    public override async Task<ProtoCart> UpdateCartLineQuantity(
        UpdateCartLineQuantityRequest request,
        ServerCallContext context)
    {
        var (actor, _) = ResolveActorOrThrow(context);
        var lineId = ParseRequiredGuid(request.LineId, "line_id", "INVALID_LINE_ID");
        var result = await updateCartLineHandler.Handle(
            new UpdateCartLineQuantityCommand(actor, lineId, request.Quantity),
            context.CancellationToken);
        return result.IsSuccess ? MapCart(result.Value) : throw TranslateError(result.Error);
    }

    /// <inheritdoc />
    public override async Task<RemoveCartLineResponse> RemoveCartLine(
        RemoveCartLineRequest request,
        ServerCallContext context)
    {
        var (actor, _) = ResolveActorOrThrow(context);
        var lineId = ParseRequiredGuid(request.LineId, "line_id", "INVALID_LINE_ID");
        var result = await removeCartLineHandler.Handle(
            new RemoveCartLineCommand(actor, lineId),
            context.CancellationToken);
        if (result.IsFailure)
        {
            throw TranslateError(result.Error);
        }

        return new RemoveCartLineResponse();
    }

    /// <inheritdoc />
    public override async Task<ProtoCheckoutQuote> GetCheckoutQuote(
        GetCheckoutQuoteRequest request,
        ServerCallContext context)
    {
        var (actor, bearerToken) = ResolveActorOrThrow(context);
        var cartVersion = ParseRequiredGuid(request.CartVersion, "cart_version", "INVALID_CART_VERSION");
        var result = await getCheckoutQuoteHandler.Handle(
            new GetCheckoutQuoteQuery(actor, cartVersion, bearerToken),
            context.CancellationToken);
        if (result.IsFailure)
        {
            throw TranslateError(result.Error);
        }

        return new ProtoCheckoutQuote
        {
            CartVersion = result.Value.CartVersion.ToString("D"),
            Total = new ProtoMoney
            {
                AmountMinor = result.Value.TotalKopecks,
                Currency = result.Value.Currency
            }
        };
    }

    /// <inheritdoc />
    public override async Task<ProtoCheckoutResponse> Checkout(
        ProtoCheckoutRequest request,
        ServerCallContext context)
    {
        var (actor, bearerToken) = ResolveActorOrThrow(context);
        var idempotencyKey = ParseRequiredGuid(request.IdempotencyKey, "idempotency_key", "INVALID_IDEMPOTENCY_KEY");
        var cartVersion = ParseRequiredGuid(request.CartVersion, "cart_version", "INVALID_CART_VERSION");

        if (request.ExpectedTotal is null || !request.ExpectedTotal.HasAmountMinor || request.ExpectedTotal.AmountMinor <= 0)
        {
            throw GrpcRichStatus.CreateException(
                StatusCode.InvalidArgument,
                "Требуется положительная подтверждённая сумма expected_total.",
                ErrorDomain,
                "INVALID_CHECKOUT_REQUEST",
                [new GrpcFieldViolation("expected_total", "Сумма должна быть положительным целым числом в копейках.", "INVALID_CHECKOUT_REQUEST")]);
        }

        var currency = request.ExpectedTotal.Currency?.Trim() ?? string.Empty;
        if (!string.Equals(currency, CurrencyRub, StringComparison.OrdinalIgnoreCase))
        {
            throw GrpcRichStatus.CreateException(
                StatusCode.InvalidArgument,
                "Поддерживается только валюта RUB.",
                ErrorDomain,
                "INVALID_CHECKOUT_REQUEST",
                [new GrpcFieldViolation("expected_total.currency", "Ожидается валюта RUB.", "INVALID_CHECKOUT_REQUEST")]);
        }

        if (string.IsNullOrWhiteSpace(request.PaymentMethodToken))
        {
            throw GrpcRichStatus.CreateException(
                StatusCode.InvalidArgument,
                "Требуется непрозрачный токен способа оплаты.",
                ErrorDomain,
                "INVALID_CHECKOUT_REQUEST",
                [new GrpcFieldViolation("payment_method_token", "Поле обязательно.", "INVALID_CHECKOUT_REQUEST")]);
        }

        var tenantId = ResolveTenantId(context);
        var result = await checkoutHandler.Handle(
            new CheckoutVersionedCommand(
                actor,
                idempotencyKey.ToString("D"),
                bearerToken,
                request.PaymentMethodToken,
                cartVersion,
                request.ExpectedTotal.AmountMinor,
                CurrencyRub,
                tenantId),
            context.CancellationToken);

        if (result.IsFailure)
        {
            throw TranslateError(result.Error);
        }

        return new ProtoCheckoutResponse
        {
            Order = MapOrder(result.Value.Order),
            Replayed = result.Value.Replayed
        };
    }

    /// <inheritdoc />
    public override async Task<ProtoOrder> GetCheckoutResult(
        GetCheckoutResultRequest request,
        ServerCallContext context)
    {
        var (actor, _) = ResolveActorOrThrow(context);
        var idempotencyKey = ParseRequiredGuid(request.IdempotencyKey, "idempotency_key", "INVALID_IDEMPOTENCY_KEY");
        var tenantId = ResolveTenantId(context);
        var result = await getCheckoutResultHandler.Handle(
            new GetCheckoutResultQuery(actor, idempotencyKey.ToString("D"), tenantId),
            context.CancellationToken);
        return result.IsSuccess ? MapOrder(result.Value) : throw TranslateError(result.Error);
    }

    /// <inheritdoc />
    public override async Task<ProtoOrder> GetOrder(GetOrderRequest request, ServerCallContext context)
    {
        var (actor, _) = ResolveActorOrThrow(context);
        var orderId = ParseRequiredGuid(request.OrderId, "order_id", "INVALID_ORDER_ID");
        var result = await getOrderHandler.Handle(new GetOrderQuery(actor, orderId), context.CancellationToken);
        return result.IsSuccess ? MapOrder(result.Value) : throw TranslateError(result.Error);
    }

    /// <inheritdoc />
    public override async Task<ProtoOrder> CancelOrder(CancelOrderRequest request, ServerCallContext context)
    {
        var (actor, _) = ResolveActorOrThrow(context);
        var orderId = ParseRequiredGuid(request.OrderId, "order_id", "INVALID_ORDER_ID");
        var result = await cancelOrderHandler.Handle(new CancelOrderCommand(actor, orderId), context.CancellationToken);
        return result.IsSuccess ? MapOrder(result.Value) : throw TranslateError(result.Error);
    }

    private static (Actor Actor, string BearerToken) ResolveActorOrThrow(ServerCallContext context)
    {
        var httpContext = context.GetHttpContext();
        var resolved = OrderActorAccessor.ResolveOptional(httpContext);
        if (resolved is null)
        {
            throw GrpcRichStatus.CreateException(
                StatusCode.Unauthenticated,
                "Требуется подтверждённый Bearer-токен покупателя.",
                ErrorDomain,
                "UNAUTHENTICATED");
        }

        return resolved.Value;
    }

    private static string? ResolveTenantId(ServerCallContext context)
    {
        var entry = context.RequestHeaders.Get(TenantHeaderName);
        return string.IsNullOrWhiteSpace(entry?.Value) ? null : entry.Value.Trim();
    }

    private static Guid ParseRequiredGuid(string? raw, string fieldName, string reason)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Guid.TryParse(raw.Trim(), out var parsed) || parsed == Guid.Empty)
        {
            throw GrpcRichStatus.CreateException(
                StatusCode.InvalidArgument,
                $"Поле {fieldName} должно быть корректным UUID.",
                ErrorDomain,
                reason,
                [new GrpcFieldViolation(fieldName, "Ожидается непустой UUID.", reason)]);
        }

        return parsed;
    }

    private static ProtoCart MapCart(CartView view)
    {
        var proto = new ProtoCart
        {
            HasLockedLines = view.HasLockedLines
        };

        if (view.Id != Guid.Empty)
        {
            proto.CartId = view.Id.ToString("D");
        }

        if (view.CartVersion is { } cartVersion && cartVersion != Guid.Empty)
        {
            proto.CartVersion = cartVersion.ToString("D");
        }

        foreach (var line in view.Lines)
        {
            var protoLine = new ProtoCartLine
            {
                LineId = line.Id.ToString("D"),
                ProductId = line.ProductId.ToString("D"),
                Quantity = line.Quantity,
                Locked = line.LockedByOrderId.HasValue
            };

            if (!string.IsNullOrWhiteSpace(line.UnavailableReason))
            {
                protoLine.UnavailableReason = line.UnavailableReason;
            }

            proto.Lines.Add(protoLine);
        }

        return proto;
    }

    private static ProtoOrder MapOrder(OrderView view)
    {
        var proto = new ProtoOrder
        {
            OrderId = view.Id.ToString("D"),
            Status = MapOrderStatus(view.Status),
            CreatedAt = Timestamp.FromDateTimeOffset(view.CreatedAtUtc.ToUniversalTime()),
            Total = new ProtoMoney
            {
                AmountMinor = view.TotalAmountKopecks,
                Currency = CurrencyRub
            }
        };

        if (!string.IsNullOrWhiteSpace(view.FailureReason))
        {
            proto.FailureCode = view.FailureReason;
        }

        foreach (var line in view.Lines)
        {
            proto.Lines.Add(new ProtoOrderLine
            {
                LineId = line.Id.ToString("D"),
                ProductId = line.ProductId.ToString("D"),
                Quantity = line.Quantity,
                UnitPrice = new ProtoMoney
                {
                    AmountMinor = line.UnitPriceKopecks,
                    Currency = CurrencyRub
                }
            });
        }

        return proto;
    }

    private static ProtoOrderStatus MapOrderStatus(DomainOrderStatus status) => status switch
    {
        DomainOrderStatus.Pending => ProtoOrderStatus.Pending,
        DomainOrderStatus.Completed => ProtoOrderStatus.Completed,
        DomainOrderStatus.Cancelled => ProtoOrderStatus.Cancelled,
        DomainOrderStatus.Expired => ProtoOrderStatus.Expired,
        DomainOrderStatus.Failed => ProtoOrderStatus.Failed,
        _ => ProtoOrderStatus.Unspecified
    };

    internal static RpcException TranslateError(DomainError error)
    {
        var code = error.Code ?? string.Empty;
        var violations = string.IsNullOrWhiteSpace(error.InvalidField)
            ? null
            : new[] { new GrpcFieldViolation(error.InvalidField, error.Description) };

        return code.ToLowerInvariant() switch
        {
            "invalid_quantity" or "invalid_line_quantity" or "quantity_overflow" or "line_quantity_overflow" =>
                GrpcRichStatus.CreateException(
                    StatusCode.InvalidArgument,
                    error.Description,
                    ErrorDomain,
                    "INVALID_QUANTITY",
                    violations ?? [new GrpcFieldViolation("quantity", error.Description, "INVALID_QUANTITY")]),

            "empty_cart" =>
                GrpcRichStatus.CreateException(StatusCode.FailedPrecondition, error.Description, ErrorDomain, "EMPTY_CART"),

            "cart_version_conflict" =>
                GrpcRichStatus.CreateException(StatusCode.Aborted, error.Description, ErrorDomain, "CART_VERSION_CONFLICT"),

            "checkout_total_changed" =>
                GrpcRichStatus.CreateException(StatusCode.Aborted, error.Description, ErrorDomain, "CHECKOUT_TOTAL_CHANGED"),

            "line_locked" or "checkout_already_in_progress" =>
                GrpcRichStatus.CreateException(StatusCode.Aborted, error.Description, ErrorDomain, "LINE_LOCKED"),

            "idempotency_key_conflict" =>
                GrpcRichStatus.CreateException(StatusCode.Aborted, error.Description, ErrorDomain, "IDEMPOTENCY_KEY_CONFLICT"),

            "idempotency_key_expired" =>
                GrpcRichStatus.CreateException(StatusCode.FailedPrecondition, error.Description, ErrorDomain, "IDEMPOTENCY_KEY_EXPIRED"),

            "checkout_result_unknown" =>
                GrpcRichStatus.CreateException(StatusCode.NotFound, error.Description, ErrorDomain, "CHECKOUT_RESULT_UNKNOWN"),

            "line_not_found" or "cart_not_found" =>
                GrpcRichStatus.CreateException(StatusCode.NotFound, error.Description, ErrorDomain, "CART_LINE_NOT_FOUND"),

            "order_not_found" =>
                GrpcRichStatus.CreateException(StatusCode.NotFound, error.Description, ErrorDomain, "ORDER_NOT_FOUND"),

            "order_cannot_be_cancelled" =>
                GrpcRichStatus.CreateException(StatusCode.FailedPrecondition, error.Description, ErrorDomain, "ORDER_CANNOT_CANCEL"),

            "order_forbidden" =>
                GrpcRichStatus.CreateException(StatusCode.PermissionDenied, error.Description, ErrorDomain, "FORBIDDEN"),

            "catalog_unavailable" =>
                GrpcRichStatus.CreateException(StatusCode.Unavailable, error.Description, ErrorDomain, "CATALOG_UNAVAILABLE"),

            "invalid_checkout_request" or "invalid_checkout_quote" =>
                GrpcRichStatus.CreateException(
                    StatusCode.InvalidArgument,
                    error.Description,
                    ErrorDomain,
                    "INVALID_CHECKOUT_REQUEST",
                    violations),

            _ => error.Type switch
            {
                ErrorType.Validation => GrpcRichStatus.CreateException(
                    StatusCode.InvalidArgument,
                    error.Description,
                    ErrorDomain,
                    "INVALID_REQUEST",
                    violations),
                ErrorType.NotFound => GrpcRichStatus.CreateException(
                    StatusCode.NotFound,
                    error.Description,
                    ErrorDomain,
                    "NOT_FOUND"),
                ErrorType.Forbidden => GrpcRichStatus.CreateException(
                    StatusCode.PermissionDenied,
                    error.Description,
                    ErrorDomain,
                    "FORBIDDEN"),
                ErrorType.Conflict => GrpcRichStatus.CreateException(
                    StatusCode.Aborted,
                    error.Description,
                    ErrorDomain,
                    "CONFLICT"),
                ErrorType.Unauthorized => GrpcRichStatus.CreateException(
                    StatusCode.Unauthenticated,
                    error.Description,
                    ErrorDomain,
                    "UNAUTHENTICATED"),
                _ => GrpcRichStatus.CreateException(
                    StatusCode.Internal,
                    "Внутренняя ошибка сервиса заказов.",
                    ErrorDomain,
                    "INTERNAL_ERROR")
            }
        };
    }
}
