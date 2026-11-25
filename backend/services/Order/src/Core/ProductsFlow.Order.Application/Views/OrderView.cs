using ProductsFlow.Order.Domain.Enums;

namespace ProductsFlow.Order.Application.Views;

/// <summary>
/// Прикладное представление заказа для HTTP-ответов и координаторов саги.
/// </summary>
/// <param name="Id">Идентификатор заказа.</param>
/// <param name="UserId">Идентификатор покупателя.</param>
/// <param name="Status">Текущий статус жизненного цикла заказа.</param>
/// <param name="Step">Текущий шаг оркестрации саги.</param>
/// <param name="Lines">Оплачиваемые товарные строки заказа.</param>
/// <param name="TotalAmount">Итоговая стоимость заказа в рублях (<see cref="decimal"/>).</param>
/// <param name="TotalAmountKopecks">Итоговая сумма авторизации/списания в целых копейках.</param>
/// <param name="FailureReason">Код причины неудачи, отмены или истечения либо <c>null</c>.</param>
/// <param name="CreatedAtUtc">Временная метка создания заказа в UTC.</param>
/// <param name="PaymentAuthorizationId">Идентификатор авторизации PSP либо <c>null</c>.</param>
public sealed record OrderView(
    Guid Id,
    Guid UserId,
    OrderStatus Status,
    SagaStep Step,
    IReadOnlyList<OrderLineView> Lines,
    decimal TotalAmount,
    long TotalAmountKopecks,
    string? FailureReason,
    DateTimeOffset CreatedAtUtc,
    Guid? PaymentAuthorizationId);
