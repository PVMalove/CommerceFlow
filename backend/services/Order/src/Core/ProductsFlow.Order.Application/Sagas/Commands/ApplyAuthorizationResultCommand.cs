using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.Enums;

namespace ProductsFlow.Order.Application.Sagas.Commands;

/// <summary>
/// Команда оркестратора саги: применение ответа платёжной авторизации PSP (включая позднюю авторизацию после отмены/истечения).
/// </summary>
/// <param name="OrderId">Идентификатор заказа.</param>
/// <param name="Outcome">Исход авторизации PSP.</param>
/// <param name="PaymentAuthorizationId">Идентификатор авторизации PSP (обязателен при <see cref="AuthorizationOutcome.Authorized"/>).</param>
public sealed record ApplyAuthorizationResultCommand(
    Guid OrderId,
    AuthorizationOutcome Outcome,
    Guid? PaymentAuthorizationId) : ICommand<OrderView>;
