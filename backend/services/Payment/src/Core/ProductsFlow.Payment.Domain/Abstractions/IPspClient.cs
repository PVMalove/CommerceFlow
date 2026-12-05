using ProductsFlow.Payment.Domain.Enums;
using ProductsFlow.Payment.Domain.ValueObjects;

namespace ProductsFlow.Payment.Domain.Abstractions;

/// <summary>
/// Вызовы платёжного провайдера с ключами идемпотентности и сверкой списания.
/// </summary>
public interface IPspClient
{
    /// <summary>
    /// Возвращает результат авторизации суммы у платёжного провайдера.
    /// </summary>
    /// <param name="paymentMethodToken">Токен платёжного провайдера; значение не предназначено для журналирования.</param>
    /// <param name="amount">Сумма авторизации в копейках; должна быть положительной.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Подтверждённый результат провайдера либо состояние неизвестного результата согласно контракту.</returns>
    Task<PspAuthorizeOutcome> AuthorizeAsync(string paymentMethodToken, long amount,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает результат списания с указанным ключом идемпотентности.
    /// </summary>
    /// <param name="paymentMethodToken">Токен платёжного провайдера; значение не предназначено для журналирования.</param>
    /// <param name="idempotencyKey">Ключ, сохраняемый при повторе одной и той же операции.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Подтверждённый результат провайдера либо состояние неизвестного результата согласно контракту.</returns>
    Task<PspCaptureOutcome> CaptureAsync(string paymentMethodToken, string idempotencyKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сверяет результат списания у PSP, не инициируя новое списание.
    /// </summary>
    /// <param name="paymentMethodToken">Токен платёжного провайдера; значение не предназначено для журналирования.</param>
    /// <param name="idempotencyKey">Ключ, сохраняемый при повторе одной и той же операции.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Подтверждённый результат провайдера либо состояние неизвестного результата согласно контракту.</returns>
    Task<PspCaptureLookupOutcome> LookupCaptureAsync(string paymentMethodToken, string idempotencyKey,
        CancellationToken cancellationToken = default);
}
