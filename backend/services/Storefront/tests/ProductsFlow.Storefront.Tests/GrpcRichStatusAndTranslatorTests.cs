using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using ProductsFlow.Storefront.Application.Errors;
using ProductsFlow.Storefront.Application.Mapping;
using ProductsFlow.Contracts.Grpc;
using ProductsFlow.Contracts.Grpc.Common;
using ProductsFlow.Order.Contracts.Grpc;
using ProtoOrder = ProductsFlow.Order.Contracts.Grpc.Order;
using Xunit;

namespace ProductsFlow.Storefront.Tests;

/// <summary>
/// Контрактные тесты wire-кодека <see cref="GrpcRichStatus"/>, переводчика ошибок <see cref="BffGrpcErrorTranslator"/>
/// и проектора <see cref="BffProtoMapper"/> по спецификации <c>bff-spec.md</c> §8.
/// </summary>
public sealed class GrpcRichStatusAndTranslatorTests
{
    /// <summary>Проверяет round-trip кодирование и декодирование ErrorInfo + BadRequest.</summary>
    [Fact]
    public void GrpcRichStatusRoundTripsErrorInfoAndFieldViolations()
    {
        var exception = GrpcRichStatus.CreateException(
            StatusCode.InvalidArgument,
            "Некорректные параметры.",
            "productsflow.order.v1",
            "INVALID_QUANTITY",
            [
                new GrpcFieldViolation("quantity", "Количество должно быть больше 0.", "INVALID_QUANTITY"),
                new GrpcFieldViolation("product_id", "Ожидается UUID.", "INVALID_PRODUCT_ID")
            ]);

        var parsed = GrpcRichStatus.TryReadError(exception, out var rich);

        Assert.True(parsed);
        Assert.NotNull(rich);
        Assert.Equal(StatusCode.InvalidArgument, rich!.StatusCode);
        Assert.Equal("productsflow.order.v1", rich.Domain);
        Assert.Equal("INVALID_QUANTITY", rich.Reason);
        Assert.Equal(2, rich.FieldViolations.Count);
        Assert.Equal("quantity", rich.FieldViolations[0].Field);
        Assert.Equal("product_id", rich.FieldViolations[1].Field);
    }

    /// <summary>Проверяет таблицу трансляции известных ошибок Catalog, Order и Identity.</summary>
    [Theory]
    [InlineData(StatusCode.NotFound, "productsflow.catalog.v1", "PRODUCT_NOT_FOUND", false, 404, "product_not_found")]
    [InlineData(StatusCode.InvalidArgument, "productsflow.catalog.v1", "INVALID_CURSOR", false, 400, "invalid_cursor")]
    [InlineData(StatusCode.Unavailable, "productsflow.catalog.v1", "SEARCH_UNAVAILABLE", false, 503, "upstream_unavailable")]
    [InlineData(StatusCode.FailedPrecondition, "productsflow.order.v1", "EMPTY_CART", true, 409, "empty_cart")]
    [InlineData(StatusCode.Aborted, "productsflow.order.v1", "CART_VERSION_CONFLICT", true, 409, "cart_version_conflict")]
    [InlineData(StatusCode.Aborted, "productsflow.order.v1", "CHECKOUT_TOTAL_CHANGED", true, 409, "checkout_total_changed")]
    [InlineData(StatusCode.Aborted, "productsflow.order.v1", "LINE_LOCKED", true, 409, "line_locked")]
    [InlineData(StatusCode.Aborted, "productsflow.order.v1", "IDEMPOTENCY_KEY_CONFLICT", true, 409, "idempotency_key_conflict")]
    [InlineData(StatusCode.FailedPrecondition, "productsflow.order.v1", "IDEMPOTENCY_KEY_EXPIRED", true, 409, "idempotency_key_expired")]
    [InlineData(StatusCode.NotFound, "productsflow.order.v1", "CHECKOUT_RESULT_UNKNOWN", false, 404, "checkout_result_unknown")]
    [InlineData(StatusCode.NotFound, "productsflow.order.v1", "CART_LINE_NOT_FOUND", false, 404, "cart_line_not_found")]
    [InlineData(StatusCode.NotFound, "productsflow.order.v1", "ORDER_NOT_FOUND", false, 404, "order_not_found")]
    [InlineData(StatusCode.FailedPrecondition, "productsflow.order.v1", "ORDER_CANNOT_CANCEL", false, 409, "order_cannot_cancel")]
    [InlineData(StatusCode.PermissionDenied, "productsflow.order.v1", "FORBIDDEN", false, 403, "forbidden")]
    [InlineData(StatusCode.InvalidArgument, "productsflow.order.v1", "INVALID_QUANTITY", true, 422, "invalid_body")]
    [InlineData(StatusCode.NotFound, "productsflow.identity.v1", "USER_NOT_FOUND", false, 403, "forbidden")]
    public void TranslatorMapsKnownRichErrorsToPublicHttpContract(
        StatusCode grpcStatus,
        string domain,
        string reason,
        bool isBodyRequest,
        int expectedHttpStatus,
        string expectedPublicCode)
    {
        var rpcException = GrpcRichStatus.CreateException(grpcStatus, "raw internal upstream text", domain, reason);

        var error = BffGrpcErrorTranslator.Translate(rpcException, isBodyRequest);

        Assert.Equal(expectedHttpStatus, error.HttpStatusCode);
        Assert.Equal(expectedPublicCode, error.Code);
        Assert.DoesNotContain("raw internal upstream text", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Неизвестные коды апстрима не пробрасывают текст наружу и возвращают 502 bad_gateway.</summary>
    [Fact]
    public void TranslatorMapsUnknownDomainOrReasonToBadGatewayWithoutLeakingDetails()
    {
        var rpcException = GrpcRichStatus.CreateException(
            StatusCode.FailedPrecondition,
            "SQL table dbo.secret_internal failed",
            "productsflow.unknown.v1",
            "MYSTERY_FAILURE");

        var error = BffGrpcErrorTranslator.Translate(rpcException);

        Assert.Equal(502, error.HttpStatusCode);
        Assert.Equal("bad_gateway", error.Code);
        Assert.DoesNotContain("SQL", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Проверяет обработку статусов OrderStatus: UNSPECIFIED → 502, неизвестный ненулевой → "unknown".</summary>
    [Fact]
    public void ProtoMapperRejectsUnspecifiedOrderStatusAndMapsUnknownEnumToUnknownString()
    {
        var baseOrder = new ProtoOrder
        {
            OrderId = Guid.NewGuid().ToString("D"),
            Status = OrderStatus.Unspecified,
            CreatedAt = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow),
            Total = new Money { AmountMinor = 150000, Currency = "RUB" }
        };

        var unspecified = BffProtoMapper.MapOrder(baseOrder);
        Assert.True(unspecified.IsFailure);
        Assert.Equal(502, unspecified.Error!.HttpStatusCode);
        Assert.Equal("bad_gateway", unspecified.Error.Code);

        baseOrder.Status = (OrderStatus)99;
        var unknown = BffProtoMapper.MapOrder(baseOrder);
        Assert.True(unknown.IsSuccess);
        Assert.Equal("unknown", unknown.Value!.Status);
    }
}
