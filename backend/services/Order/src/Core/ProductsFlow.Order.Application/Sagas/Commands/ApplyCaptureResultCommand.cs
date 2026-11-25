using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Views;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Команда оркестратора саги: завершение заказа после списания средств PSP и публикация Kafka-ready события <c>order.completed.v1</c>.
/// </summary>
/// <param name="OrderId">Идентификатор заказа.</param>
/// <param name="PaymentAuthorizationId">Идентификатор списанной авторизации PSP.</param>
/// <param name="CausationId">Идентификатор входящего сообщения списания (causation для outbox/Kafka).</param>
public sealed record ApplyCaptureResultCommand(
    Guid OrderId,
    Guid PaymentAuthorizationId,
    Guid CausationId) : ICommand<OrderView>;
