using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Snapshots;

/// <summary>
/// Неизменяемый снимок state-based агрегата заказа для сохранения в PostgreSQL и восстановления без повторной генерации событий.
/// </summary>
/// <param name="Id">Строго типизированный идентификатор заказа.</param>
/// <param name="UserId">Строго типизированный идентификатор покупателя.</param>
/// <param name="Status">Текущее состояние жизненного цикла заказа.</param>
/// <param name="Step">Текущий этап оркестрации саги.</param>
/// <param name="Lines">Неизменяемый снимок товарных строк заказа.</param>
/// <param name="FailureReason">Код причины неуспешного завершения, отмены или истечения либо <c>null</c>.</param>
/// <param name="CreatedAtUtc">Временная метка создания заказа в UTC.</param>
/// <param name="PaymentAuthorizationId">Идентификатор платёжной авторизации PSP либо <c>null</c>.</param>
public sealed record OrderState(
    OrderId Id,
    CustomerId UserId,
    OrderStatus Status,
    SagaStep Step,
    IReadOnlyList<OrderLine> Lines,
    string? FailureReason,
    DateTimeOffset CreatedAtUtc,
    PaymentAuthorizationId? PaymentAuthorizationId);
