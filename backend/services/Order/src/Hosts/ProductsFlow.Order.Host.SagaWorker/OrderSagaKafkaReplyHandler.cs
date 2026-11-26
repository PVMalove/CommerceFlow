using System.Text.Json;
using Microsoft.Extensions.Logging;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Sagas.Commands;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Messaging.Kafka;

namespace ProductsFlow.Order.Host.SagaWorker;

/// <summary>
/// Маршрутизирует декодированные ответы участников саги из Apache Kafka (<c>productsflow.order.saga.replies.v1</c>)
/// в соответствующие CQRS-обработчики <c>ProductsFlow.Order.Application</c>.
/// </summary>
/// <param name="reservationHandler">Обработчик результата складского резервирования.</param>
/// <param name="authorizationHandler">Обработчик результата авторизации платежа PSP.</param>
/// <param name="allocationHandler">Обработчик подтверждения выделения склада (Pivot).</param>
/// <param name="captureHandler">Обработчик завершения списания PSP и генерации <c>OrderCompleted</c>.</param>
/// <param name="releaseHandler">Обработчик освобождения или истечения складского резерва.</param>
/// <param name="producer">Продюсер Kafka для маршрутизации битых JSON-полезных нагрузок в DLQ.</param>
/// <param name="logger">Структурированный журнал воркера саги.</param>
public sealed class OrderSagaKafkaReplyHandler(
    ICommandHandler<ApplyReservationResultCommand, OrderView> reservationHandler,
    ICommandHandler<ApplyAuthorizationResultCommand, OrderView> authorizationHandler,
    ICommandHandler<ApplyAllocationResultCommand, OrderView> allocationHandler,
    ICommandHandler<ApplyCaptureResultCommand, OrderView> captureHandler,
    ICommandHandler<ApplyReservationReleaseCommand, OrderView> releaseHandler,
    IOrderEventProducer producer,
    ILogger<OrderSagaKafkaReplyHandler> logger) : IOrderKafkaReplyHandler
{
    /// <inheritdoc />
    public async Task HandleAsync(OrderKafkaEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(envelope.PayloadJson);
        }
        catch (JsonException)
        {
            await producer.PublishDeadLetterAsync(
                OrderKafkaTopics.SagaReplies,
                OrderKafkaTopics.FormatOrderPartitionKey(envelope.OrderId),
                System.Text.Encoding.UTF8.GetBytes(envelope.PayloadJson),
                "invalid_json_payload",
                cancellationToken);
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            switch (envelope.EventType)
            {
                case "inventory.reserved.v1":
                {
                    var confirmed = ReadGuidArray(root, "confirmed_product_ids");
                    var result = await reservationHandler.Handle(
                        new ApplyReservationResultCommand(envelope.OrderId, confirmed),
                        cancellationToken);
                    if (result.IsFailure)
                    {
                        OrderSagaWorkerLog.ReplyCommandFailed(logger, envelope.EventType, envelope.OrderId,
                            result.Error.Code);
                    }

                    break;
                }
                case "payment.authorized.v1":
                {
                    var outcome = ParseAuthorizationOutcome(root);
                    var authId = ReadOptionalGuid(root, "payment_authorization_id");
                    var result = await authorizationHandler.Handle(
                        new ApplyAuthorizationResultCommand(envelope.OrderId, outcome, authId),
                        cancellationToken);
                    if (result.IsFailure)
                    {
                        OrderSagaWorkerLog.ReplyCommandFailed(logger, envelope.EventType, envelope.OrderId,
                            result.Error.Code);
                    }

                    break;
                }
                case "inventory.allocated.v1":
                {
                    var result = await allocationHandler.Handle(
                        new ApplyAllocationResultCommand(envelope.OrderId),
                        cancellationToken);
                    if (result.IsFailure)
                    {
                        OrderSagaWorkerLog.ReplyCommandFailed(logger, envelope.EventType, envelope.OrderId,
                            result.Error.Code);
                    }

                    break;
                }
                case "payment.captured.v1":
                {
                    var authId = ReadOptionalGuid(root, "payment_authorization_id") ?? Guid.Empty;
                    var result = await captureHandler.Handle(
                        new ApplyCaptureResultCommand(envelope.OrderId, authId, envelope.EventId),
                        cancellationToken);
                    if (result.IsFailure)
                    {
                        OrderSagaWorkerLog.ReplyCommandFailed(logger, envelope.EventType, envelope.OrderId,
                            result.Error.Code);
                    }

                    break;
                }
                case "inventory.released.v1":
                {
                    var reason = ParseReleaseReason(root);
                    var result = await releaseHandler.Handle(
                        new ApplyReservationReleaseCommand(envelope.OrderId, reason),
                        cancellationToken);
                    if (result.IsFailure)
                    {
                        OrderSagaWorkerLog.ReplyCommandFailed(logger, envelope.EventType, envelope.OrderId,
                            result.Error.Code);
                    }

                    break;
                }
                default:
                    OrderSagaWorkerLog.UnknownReplyEventType(logger, envelope.EventType, envelope.EventId);
                    break;
            }
        }
    }

    private static Guid[] ReadGuidArray(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<Guid>(array.GetArrayLength());
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && Guid.TryParse(item.GetString(), out var id))
            {
                list.Add(id);
            }
        }

        return list.ToArray();
    }

    private static Guid? ReadOptionalGuid(JsonElement root, string propertyName)
    {
        if (root.TryGetProperty(propertyName, out var prop)
            && prop.ValueKind == JsonValueKind.String
            && Guid.TryParse(prop.GetString(), out var id))
        {
            return id;
        }

        return null;
    }

    private static AuthorizationOutcome ParseAuthorizationOutcome(JsonElement root)
    {
        var raw = root.TryGetProperty("outcome", out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

        return raw?.ToLowerInvariant() switch
        {
            "authorized" => AuthorizationOutcome.Authorized,
            "timed_out" or "timedout" => AuthorizationOutcome.TimedOut,
            _ => AuthorizationOutcome.Declined
        };
    }

    private static ReleaseReason ParseReleaseReason(JsonElement root)
    {
        var raw = root.TryGetProperty("reason", out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

        return string.Equals(raw, "expired", StringComparison.OrdinalIgnoreCase)
            ? ReleaseReason.Expired
            : ReleaseReason.Manual;
    }
}
