using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Snapshots;

/// <summary>
/// Снимок заказа для восстановления без повторного выполнения операций.
/// </summary>
/// <param name="Id">Идентификатор записи.</param>
/// <param name="UserId">Идентификатор пользователя.</param>
/// <param name="Status">Текущее состояние жизненного цикла.</param>
/// <param name="Step">Текущий этап саги оформления.</param>
/// <param name="Lines">Строки агрегата, доступные только для чтения.</param>
/// <param name="FailureReason">Причина неуспешного завершения; <c>null</c>, если причина не установлена.</param>
/// <param name="CreatedAt">Время создания записи с часовым поясом.</param>
/// <param name="PaymentAuthorizationId">Идентификатор известной авторизации платежа либо <c>null</c>.</param>
public sealed record OrderState(
    Guid Id,
    Guid UserId,
    OrderStatus Status,
    SagaStep Step,
    IReadOnlyList<OrderLine> Lines,
    string? FailureReason,
    DateTimeOffset CreatedAt,
    Guid? PaymentAuthorizationId);
