using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Payment.Domain.Enums;
using ProductsFlow.Payment.Domain.Errors;
using ProductsFlow.Payment.Domain.Snapshots;
using ProductsFlow.Payment.Domain.ValueObjects;

namespace ProductsFlow.Payment.Domain.Aggregates;

/// <summary>
/// Корень агрегата авторизации: контролирует списание, отмену и сверку неизвестного результата PSP.
/// </summary>
public sealed class PaymentAuthorization
{
    /// <summary>
    /// Восстанавливает сохранённые поля без повторного обращения к PSP.
    /// </summary>
    private PaymentAuthorization(PaymentState state)
    {
        Id = state.Id;
        IdempotencyKey = state.IdempotencyKey;
        Amount = state.Amount;
        PaymentMethodToken = state.PaymentMethodToken;
        Status = state.Status;
        VoidIdempotencyKey = state.VoidIdempotencyKey;
        CaptureIdempotencyKey = state.CaptureIdempotencyKey;
        CreatedAt = state.CreatedAt;
    }

    /// <summary>
    /// Идентификатор авторизации.
    /// </summary>
    public Guid Id
    {
        get;
    }

    /// <summary>
    /// Ключ исходной операции авторизации.
    /// </summary>
    public string IdempotencyKey
    {
        get;
    }

    /// <summary>
    /// Положительная сумма авторизации в копейках.
    /// </summary>
    public long Amount
    {
        get;
    }

    /// <summary>
    /// Токен PSP; не должен попадать в журналы.
    /// </summary>
    public string PaymentMethodToken
    {
        get;
    }

    /// <summary>
    /// Текущий статус; изменяется только операциями агрегата.
    /// </summary>
    public PaymentAuthorizationStatus Status
    {
        get;
        private set;
    }

    /// <summary>
    /// Ключ выполненной отмены авторизации.
    /// </summary>
    public string? VoidIdempotencyKey
    {
        get;
        private set;
    }

    /// <summary>
    /// Ключ последнего списания или операции, ожидающей сверки.
    /// </summary>
    public string? CaptureIdempotencyKey
    {
        get;
        private set;
    }

    /// <summary>
    /// Время создания авторизации в UTC.
    /// </summary>
    public DateTimeOffset CreatedAt
    {
        get;
    }

    /// <summary>
    /// Создаёт авторизацию по результату PSP; неположительная сумма возвращается как ошибка валидации.
    /// </summary>
    /// <param name="key">Ключ идемпотентности операции.</param>
    /// <param name="amount">Сумма авторизации в копейках; должна быть положительной.</param>
    /// <param name="token">Токен платёжного провайдера; значение не журналируется.</param>
    /// <param name="outcome">Подтверждённый результат операции PSP.</param>
    /// <param name="occurredAtUtc">Явное время создания в UTC.</param> 
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Передан неизвестный результат авторизации PSP.</exception>
    public static Result<PaymentAuthorization, DomainError> Create(
        string key,
        long amount,
        string token,
        PspAuthorizeOutcome outcome,
        DateTimeOffset occurredAtUtc)
    {
        if (occurredAtUtc == default)
        {
            return Result.Failure<PaymentAuthorization, DomainError>(PaymentErrors.InvalidTimestamp());
        }

        var amountResult = PaymentAmount.Create(amount);
        if (amountResult.IsFailure)
        {
            return Result.Failure<PaymentAuthorization, DomainError>(amountResult.Error);
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return Result.Failure<PaymentAuthorization, DomainError>(PaymentErrors.InvalidIdempotencyKey());
        }

        var status = outcome switch
        {
            PspAuthorizeOutcome.Success => PaymentAuthorizationStatus.Authorized,
            PspAuthorizeOutcome.Decline => PaymentAuthorizationStatus.Declined,
            PspAuthorizeOutcome.Timeout => PaymentAuthorizationStatus.AuthorizationUnknown,
            _ => throw new ArgumentOutOfRangeException(nameof(outcome))
        };
        var value = new PaymentAuthorization(
            new(
                Id: Guid.NewGuid(),
                key,
                amountResult.Value.Kopecks,
                token,
                status,
                VoidIdempotencyKey: null,
                CaptureIdempotencyKey: null,
                occurredAtUtc));
        return Result.Success<PaymentAuthorization, DomainError>(value);
    }

    /// <summary>
    /// Восстанавливает доверенный снимок из хранилища без выполнения бизнес-операций.
    /// </summary>
    /// <param name="state">Доверенный снимок сохранённого состояния агрегата.</param>
    /// <returns>Восстановленный агрегат без накопленных событий прежних операций.</returns>
    public static PaymentAuthorization Reconstitute(PaymentState state) => 
        new(state);

    /// <summary>
    /// Возвращает неизменяемый снимок текущего состояния для сохранения.
    /// </summary>
    /// <returns>Снимок текущих полей; его создание не очищает события.</returns>
    public PaymentState Snapshot() =>
        new(Id, IdempotencyKey, Amount, PaymentMethodToken, Status, VoidIdempotencyKey,
            CaptureIdempotencyKey, CreatedAt);

    /// <summary>
    /// Отменяет авторизованный платёж; повтор с тем же ключом идемпотентен.
    /// </summary>
    /// <param name="key">Ключ идемпотентности операции.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> Void(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return UnitResult.Failure(PaymentErrors.InvalidIdempotencyKey());
        }

        if (VoidIdempotencyKey == key)
        {
            return UnitResult.Success<DomainError>();
        }

        if (Status != PaymentAuthorizationStatus.Authorized)
        {
            return UnitResult.Failure(PaymentErrors.InvalidAuthorizationState());
        }

        VoidIdempotencyKey = key;
        Status = PaymentAuthorizationStatus.Voided;
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Фиксирует результат списания; новый ключ запрещён, пока предыдущее списание ожидает сверки.
    /// </summary>
    /// <param name="key">Ключ идемпотентности операции.</param>
    /// <param name="outcome">Подтверждённый результат операции PSP.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Передан неизвестный результат списания PSP.</exception>
    public UnitResult<DomainError> Capture(string key, PspCaptureOutcome outcome)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return UnitResult.Failure(PaymentErrors.InvalidIdempotencyKey());
        }

        if (CaptureIdempotencyKey == key)
        {
            return UnitResult.Success<DomainError>();
        }

        if (Status == PaymentAuthorizationStatus.CaptureUnknown)
        {
            return UnitResult.Failure(PaymentErrors.CapturePendingReconciliation());
        }

        if (Status != PaymentAuthorizationStatus.Authorized)
        {
            return UnitResult.Failure(PaymentErrors.InvalidAuthorizationState());
        }

        var status = outcome switch
        {
            PspCaptureOutcome.Captured => PaymentAuthorizationStatus.Captured,
            PspCaptureOutcome.Unknown => PaymentAuthorizationStatus.CaptureUnknown,
            _ => throw new ArgumentOutOfRangeException(nameof(outcome))
        };
        CaptureIdempotencyKey = key;
        Status = status;
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Применяет ответ PSP к попытке списания, ожидающей сверки.
    /// Подтверждённое отсутствие списания разрешает новую попытку, а неопределённый ответ оставляет текущую попытку в ожидании.
    /// </summary>
    /// <param name="key">Ключ идемпотентности исходной попытки списания.</param>
    /// <param name="outcome">Ответ PSP на запрос сверки, в том числе <see cref="PspCaptureLookupOutcome.Unknown"/>.</param>
    /// <returns>Успех обработки ответа либо доменная ошибка. Итог списания отражает <see cref="Status"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Для ожидающей попытки передано недопустимое значение <paramref name="outcome"/>.</exception>
    public UnitResult<DomainError> ReconcileCapture(string key, PspCaptureLookupOutcome outcome)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return UnitResult.Failure(PaymentErrors.InvalidIdempotencyKey());
        }

        if (CaptureIdempotencyKey != key)
        {
            return UnitResult.Failure(PaymentErrors.AuthorizationNotFound());
        }

        if (Status != PaymentAuthorizationStatus.CaptureUnknown)
        {
            return UnitResult.Success<DomainError>();
        }

        Status = outcome switch
        {
            PspCaptureLookupOutcome.Captured => PaymentAuthorizationStatus.Captured,
            PspCaptureLookupOutcome.NotFound => PaymentAuthorizationStatus.Authorized,
            PspCaptureLookupOutcome.Unknown => PaymentAuthorizationStatus.CaptureUnknown,
            _ => throw new ArgumentOutOfRangeException(nameof(outcome))
        };
        return UnitResult.Success<DomainError>();
    }
}
