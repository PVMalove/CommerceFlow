using Google.Protobuf;
using Grpc.Core;

namespace ProductsFlow.Contracts.Grpc;

/// <summary>
/// Деталь ошибки поля запроса, передаваемая через <c>google.rpc.BadRequest.FieldViolation</c>.
/// </summary>
/// <param name="Field">Имя поля запроса в <c>snake_case</c>.</param>
/// <param name="Description">Человекочитаемое описание нарушения.</param>
/// <param name="Reason">Опциональный стабильный код причины.</param>
public sealed record GrpcFieldViolation(string Field, string Description, string? Reason = null);

/// <summary>
/// Разобранная структурированная ошибка gRPC из <c>grpc-status-details-bin</c>
/// (<c>google.rpc.Status</c> + <c>google.rpc.ErrorInfo</c> + <c>google.rpc.BadRequest</c>).
/// </summary>
/// <param name="StatusCode">Код статуса gRPC.</param>
/// <param name="Message">Текст сообщения из <c>google.rpc.Status</c>.</param>
/// <param name="Domain">Домен ошибки из <c>google.rpc.ErrorInfo.domain</c> (например, <c>productsflow.order.v1</c>).</param>
/// <param name="Reason">Стабильный код причины в верхнем регистре (например, <c>CHECKOUT_TOTAL_CHANGED</c>).</param>
/// <param name="FieldViolations">Опциональный список нарушений полей из <c>google.rpc.BadRequest</c>.</param>
public sealed record GrpcRichError(
    StatusCode StatusCode,
    string Message,
    string Domain,
    string Reason,
    IReadOnlyList<GrpcFieldViolation> FieldViolations);

/// <summary>
/// Wire-совместимый кодек <c>google.rpc.Status</c> в бинарном трейлере <c>grpc-status-details-bin</c>
/// с поддержкой <c>type.googleapis.com/google.rpc.ErrorInfo</c> и <c>type.googleapis.com/google.rpc.BadRequest</c>.
/// </summary>
public static class GrpcRichStatus
{
    /// <summary>
    /// Стандартное имя бинарного трейлера gRPC Rich Error Model.
    /// </summary>
    public const string DetailsTrailerKey = "grpc-status-details-bin";

    private const string ErrorInfoTypeUrl = "type.googleapis.com/google.rpc.ErrorInfo";
    private const string BadRequestTypeUrl = "type.googleapis.com/google.rpc.BadRequest";

    /// <summary>
    /// Создаёт <see cref="RpcException"/> с закодированным <c>google.rpc.Status</c> в <c>grpc-status-details-bin</c>.
    /// </summary>
    /// <param name="statusCode">Код статуса gRPC.</param>
    /// <param name="message">Безопасное сообщение об ошибке.</param>
    /// <param name="domain">Домен сервиса (<c>productsflow.catalog.v1</c>, <c>productsflow.order.v1</c>, <c>productsflow.identity.v1</c>).</param>
    /// <param name="reason">Стабильный код причины в верхнем регистре.</param>
    /// <param name="fieldViolations">Опциональные нарушения полей запроса.</param>
    /// <returns>Исключение <see cref="RpcException"/>, готовое к выбросу из gRPC-сервиса.</returns>
    public static RpcException CreateException(
        StatusCode statusCode,
        string message,
        string domain,
        string reason,
        IReadOnlyList<GrpcFieldViolation>? fieldViolations = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var safeMessage = message ?? string.Empty;
        var payload = EncodeStatus((int)statusCode, safeMessage, domain, reason, fieldViolations);
        var trailers = new Metadata { { DetailsTrailerKey, payload } };
        return new RpcException(new Status(statusCode, safeMessage), trailers);
    }

    /// <summary>
    /// Извлекает структурированную ошибку <see cref="GrpcRichError"/> из трейлера <c>grpc-status-details-bin</c>.
    /// </summary>
    /// <param name="exception">Исключение вызова gRPC.</param>
    /// <param name="error">Разобранная ошибка либо <c>null</c>, если трейлер отсутствует или повреждён.</param>
    /// <returns><c>true</c>, если найдена валидная запись <c>google.rpc.ErrorInfo</c>.</returns>
    public static bool TryReadError(RpcException exception, out GrpcRichError? error)
    {
        ArgumentNullException.ThrowIfNull(exception);
        error = null;

        var entry = exception.Trailers.Get(DetailsTrailerKey);
        if (entry is null || !entry.IsBinary || entry.ValueBytes is not { Length: > 0 } bytes)
        {
            return false;
        }

        try
        {
            var decoded = DecodeStatus(bytes, exception.StatusCode);
            if (decoded is null)
            {
                return false;
            }

            error = decoded;
            return true;
        }
        catch (InvalidProtocolBufferException)
        {
            return false;
        }
    }

    private static byte[] EncodeStatus(
        int code,
        string message,
        string domain,
        string reason,
        IReadOnlyList<GrpcFieldViolation>? fieldViolations)
    {
        var errorInfoBytes = EncodeErrorInfo(reason, domain);
        var errorInfoAny = EncodeAny(ErrorInfoTypeUrl, errorInfoBytes);

        byte[]? badRequestAny = null;
        if (fieldViolations is { Count: > 0 })
        {
            badRequestAny = EncodeAny(BadRequestTypeUrl, EncodeBadRequest(fieldViolations));
        }

        using var stream = new MemoryStream();
        using (var output = new CodedOutputStream(stream, leaveOpen: true))
        {
            if (code != 0)
            {
                output.WriteTag(1, WireFormat.WireType.Varint);
                output.WriteInt32(code);
            }

            if (message.Length > 0)
            {
                output.WriteTag(2, WireFormat.WireType.LengthDelimited);
                output.WriteString(message);
            }

            output.WriteTag(3, WireFormat.WireType.LengthDelimited);
            output.WriteBytes(ByteString.CopyFrom(errorInfoAny));

            if (badRequestAny is not null)
            {
                output.WriteTag(3, WireFormat.WireType.LengthDelimited);
                output.WriteBytes(ByteString.CopyFrom(badRequestAny));
            }
        }

        return stream.ToArray();
    }

    private static byte[] EncodeAny(string typeUrl, byte[] value)
    {
        using var stream = new MemoryStream();
        using (var output = new CodedOutputStream(stream, leaveOpen: true))
        {
            output.WriteTag(1, WireFormat.WireType.LengthDelimited);
            output.WriteString(typeUrl);
            if (value.Length > 0)
            {
                output.WriteTag(2, WireFormat.WireType.LengthDelimited);
                output.WriteBytes(ByteString.CopyFrom(value));
            }
        }

        return stream.ToArray();
    }

    private static byte[] EncodeErrorInfo(string reason, string domain)
    {
        using var stream = new MemoryStream();
        using (var output = new CodedOutputStream(stream, leaveOpen: true))
        {
            output.WriteTag(1, WireFormat.WireType.LengthDelimited);
            output.WriteString(reason);
            output.WriteTag(2, WireFormat.WireType.LengthDelimited);
            output.WriteString(domain);
        }

        return stream.ToArray();
    }

    private static byte[] EncodeBadRequest(IReadOnlyList<GrpcFieldViolation> violations)
    {
        using var stream = new MemoryStream();
        using (var output = new CodedOutputStream(stream, leaveOpen: true))
        {
            foreach (var violation in violations)
            {
                using var itemStream = new MemoryStream();
                using (var itemOutput = new CodedOutputStream(itemStream, leaveOpen: true))
                {
                    if (!string.IsNullOrEmpty(violation.Field))
                    {
                        itemOutput.WriteTag(1, WireFormat.WireType.LengthDelimited);
                        itemOutput.WriteString(violation.Field);
                    }

                    if (!string.IsNullOrEmpty(violation.Description))
                    {
                        itemOutput.WriteTag(2, WireFormat.WireType.LengthDelimited);
                        itemOutput.WriteString(violation.Description);
                    }

                    if (!string.IsNullOrEmpty(violation.Reason))
                    {
                        itemOutput.WriteTag(3, WireFormat.WireType.LengthDelimited);
                        itemOutput.WriteString(violation.Reason);
                    }
                }

                output.WriteTag(1, WireFormat.WireType.LengthDelimited);
                output.WriteBytes(ByteString.CopyFrom(itemStream.ToArray()));
            }
        }

        return stream.ToArray();
    }

    private static GrpcRichError? DecodeStatus(byte[] bytes, StatusCode fallbackCode)
    {
        var statusCode = fallbackCode;
        var message = string.Empty;
        string? domain = null;
        string? reason = null;
        var violations = new List<GrpcFieldViolation>();

        var input = new CodedInputStream(bytes);
        while (!input.IsAtEnd)
        {
            var tag = input.ReadTag();
            switch (WireFormat.GetTagFieldNumber(tag))
            {
                case 1:
                    statusCode = (StatusCode)input.ReadInt32();
                    break;
                case 2:
                    message = input.ReadString();
                    break;
                case 3:
                    var anyBytes = input.ReadBytes().ToByteArray();
                    DecodeAny(anyBytes, ref domain, ref reason, violations);
                    break;
                default:
                    input.SkipLastField();
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(reason))
        {
            return null;
        }

        return new GrpcRichError(statusCode, message, domain, reason, violations);
    }

    private static void DecodeAny(
        byte[] anyBytes,
        ref string? domain,
        ref string? reason,
        List<GrpcFieldViolation> violations)
    {
        var typeUrl = string.Empty;
        byte[] value = [];
        var input = new CodedInputStream(anyBytes);
        while (!input.IsAtEnd)
        {
            var tag = input.ReadTag();
            switch (WireFormat.GetTagFieldNumber(tag))
            {
                case 1:
                    typeUrl = input.ReadString();
                    break;
                case 2:
                    value = input.ReadBytes().ToByteArray();
                    break;
                default:
                    input.SkipLastField();
                    break;
            }
        }

        if (string.Equals(typeUrl, ErrorInfoTypeUrl, StringComparison.Ordinal))
        {
            var infoInput = new CodedInputStream(value);
            while (!infoInput.IsAtEnd)
            {
                var tag = infoInput.ReadTag();
                switch (WireFormat.GetTagFieldNumber(tag))
                {
                    case 1:
                        reason = infoInput.ReadString();
                        break;
                    case 2:
                        domain = infoInput.ReadString();
                        break;
                    default:
                        infoInput.SkipLastField();
                        break;
                }
            }
        }
        else if (string.Equals(typeUrl, BadRequestTypeUrl, StringComparison.Ordinal))
        {
            var badInput = new CodedInputStream(value);
            while (!badInput.IsAtEnd)
            {
                var tag = badInput.ReadTag();
                if (WireFormat.GetTagFieldNumber(tag) == 1)
                {
                    var fieldBytes = badInput.ReadBytes().ToByteArray();
                    violations.Add(DecodeFieldViolation(fieldBytes));
                }
                else
                {
                    badInput.SkipLastField();
                }
            }
        }
    }

    private static GrpcFieldViolation DecodeFieldViolation(byte[] bytes)
    {
        var field = string.Empty;
        var description = string.Empty;
        string? reason = null;
        var input = new CodedInputStream(bytes);
        while (!input.IsAtEnd)
        {
            var tag = input.ReadTag();
            switch (WireFormat.GetTagFieldNumber(tag))
            {
                case 1:
                    field = input.ReadString();
                    break;
                case 2:
                    description = input.ReadString();
                    break;
                case 3:
                    reason = input.ReadString();
                    break;
                default:
                    input.SkipLastField();
                    break;
            }
        }

        return new GrpcFieldViolation(field, description, reason);
    }
}
