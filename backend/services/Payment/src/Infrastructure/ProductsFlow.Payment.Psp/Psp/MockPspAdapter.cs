using ProductsFlow.Payment.Domain.Abstractions;
using ProductsFlow.Payment.Domain.Enums;
using ProductsFlow.Payment.Domain.ValueObjects;

namespace ProductsFlow.Payment.Infrastructure.Psp;

/// <summary>
/// Детерминированные сценарии PSP для явно заданного непроизводственного окружения.
/// </summary>
public sealed class MockPspAdapter : IPspClient
{
    private MockPspAdapter()
    {
    }

    /// <summary>
    /// Создаёт детерминированный PSP только для явно заданного непроизводственного окружения.
    /// </summary>
    /// <param name="environment">Явно заданное непроизводственное окружение тестового PSP.</param>
    /// <returns>Адаптер детерминированных сценариев PSP для тестового окружения.</returns>
    /// <exception cref="InvalidOperationException">Окружение не задано либо является производственным.</exception>
    public static MockPspAdapter Create(string environment)
    {
        if (string.IsNullOrWhiteSpace(environment) || environment.Equals("prod", StringComparison.OrdinalIgnoreCase) ||
            environment.Equals("production", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The test PSP requires an explicitly non-production environment.");
        }

        return new MockPspAdapter();
    }

    /// <summary>
    /// Возвращает результат авторизации суммы у платёжного провайдера.
    /// </summary>
    /// <param name="paymentMethodToken">Токен платёжного провайдера; значение не предназначено для журналирования.</param>
    /// <param name="amount">Сумма авторизации в копейках; должна быть положительной.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — подтверждённый результат провайдера либо состояние неизвестного результата согласно контракту.</returns>
    /// <exception cref="UnknownPspScenarioTokenException">Токен не соответствует поддерживаемому тестовому сценарию PSP.</exception>
    public Task<PspAuthorizeOutcome> AuthorizeAsync(string paymentMethodToken, long amount,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(paymentMethodToken switch
        {
            "success" or "unknown_capture" => PspAuthorizeOutcome.Success,
            "decline" => PspAuthorizeOutcome.Decline,
            "timeout" => PspAuthorizeOutcome.Timeout,
            _ => throw new UnknownPspScenarioTokenException()
        });
    }

    /// <summary>
    /// Возвращает результат списания с указанным ключом идемпотентности.
    /// </summary>
    /// <param name="paymentMethodToken">Токен платёжного провайдера; значение не предназначено для журналирования.</param>
    /// <param name="idempotencyKey">Ключ, сохраняемый при повторе одной и той же операции.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — подтверждённый результат провайдера либо состояние неизвестного результата согласно контракту.</returns>
    /// <exception cref="UnknownPspScenarioTokenException">Токен не соответствует поддерживаемому тестовому сценарию PSP.</exception>
    public Task<PspCaptureOutcome> CaptureAsync(string paymentMethodToken, string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(paymentMethodToken switch
        {
            "success" => PspCaptureOutcome.Captured,
            "unknown_capture" => PspCaptureOutcome.Unknown,
            _ => throw new UnknownPspScenarioTokenException()
        });
    }

    /// <summary>
    /// Сверяет результат списания у PSP, не инициируя новое списание.
    /// </summary>
    /// <param name="paymentMethodToken">Токен платёжного провайдера; значение не предназначено для журналирования.</param>
    /// <param name="idempotencyKey">Ключ, сохраняемый при повторе одной и той же операции.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — подтверждённый результат провайдера либо состояние неизвестного результата согласно контракту.</returns>
    /// <exception cref="UnknownPspScenarioTokenException">Токен не соответствует поддерживаемому тестовому сценарию PSP.</exception>
    public Task<PspCaptureLookupOutcome> LookupCaptureAsync(string paymentMethodToken, string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(paymentMethodToken switch
        {
            "success" or "unknown_capture" => PspCaptureLookupOutcome.Captured,
            _ => throw new UnknownPspScenarioTokenException()
        });
    }
}
