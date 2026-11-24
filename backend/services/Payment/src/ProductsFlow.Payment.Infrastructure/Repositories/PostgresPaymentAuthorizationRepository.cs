using Microsoft.EntityFrameworkCore;
using EFCore.PostgresExtensions.Extensions;
using ProductsFlow.Persistence.Postgres.EntityFramework;
using ProductsFlow.Payment.Domain.Aggregates;
using ProductsFlow.Payment.Domain.Repositories;
using ProductsFlow.Payment.Domain.Snapshots;
using ProductsFlow.Payment.Infrastructure.Persistence;
using ProductsFlow.Payment.Infrastructure.Persistence.Configurations;
using ProductsFlow.Payment.Infrastructure.Persistence.Models;

namespace ProductsFlow.Payment.Infrastructure.Repositories;

/// <summary>
/// Хранение авторизаций PSP в текущей транзакции PostgreSQL.
/// </summary>
/// <param name="context">Контекст EF Core, разделяемый операциями текущей транзакции.</param>
public sealed class PostgresPaymentAuthorizationRepository(PaymentDbContext context) : IPaymentAuthorizationRepository
{
    /// <summary>
    /// Возвращает авторизацию по ключу авторизации, отмены или списания.
    /// </summary>
    /// <param name="key">Ключ идемпотентности операции.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    public Task<PaymentAuthorization?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default) =>
        LoadAsync(
            context.Authorizations.Where(payment =>
                payment.IdempotencyKey == key || payment.VoidIdempotencyKey == key ||
                payment.CaptureIdempotencyKey == key), ct);

    /// <summary>
    /// Возвращает авторизацию и блокирует её строку до завершения текущей транзакции.
    /// </summary>
    /// <param name="id">Идентификатор записи.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует.</exception>
    public Task<PaymentAuthorization?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        context.RequireTransaction();
        return LoadAsync(
            context.Authorizations.Where(payment => payment.Id == id).ForUpdate(), ct);
    }

    /// <summary>
    /// Вставляет авторизацию с ON CONFLICT по ключу идемпотентности без отдельной предварительной проверки.
    /// </summary>
    /// <param name="payment">Авторизация с изменениями, подготовленными агрегатом.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — <c>true</c> для новой авторизации; <c>false</c> при существующем ключе авторизации.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует.</exception>
    public async Task<bool> AddAsync(PaymentAuthorization payment, CancellationToken ct = default)
    {
        context.RequireTransaction();
        return await PostgresInsert.TryAddAsync(context, new PaymentAuthorizationRow
        {
            Id = payment.Id, IdempotencyKey = payment.IdempotencyKey, Amount = checked((int)payment.Amount),
            PaymentMethodToken = payment.PaymentMethodToken, Status = payment.Status,
            VoidIdempotencyKey = payment.VoidIdempotencyKey,
            CaptureIdempotencyKey = payment.CaptureIdempotencyKey, CreatedAt = payment.CreatedAt.ToUniversalTime()
        }, "payment_authorizations_idempotency_key_key", ct);
    }

    /// <summary>
    /// Обновляет только статус и ключи отмены и списания существующей авторизации.
    /// </summary>
    /// <param name="payment">Авторизация с изменениями, подготовленными агрегатом.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    /// <exception cref="InvalidOperationException">Авторизация отсутствует либо активная транзакция не открыта.</exception>
    public async Task SaveAsync(PaymentAuthorization payment, CancellationToken ct = default)
    {
        context.RequireTransaction();
        var affected = await context.Authorizations.Where(row => row.Id == payment.Id).ExecuteUpdateAsync(setters =>
            setters
                .SetProperty(row => row.Status, payment.Status)
                .SetProperty(row => row.VoidIdempotencyKey, payment.VoidIdempotencyKey)
                .SetProperty(row => row.CaptureIdempotencyKey, payment.CaptureIdempotencyKey), ct);
        if (affected != 1)
        {
            throw new InvalidOperationException("Payment authorization must exist before saving.");
        }
    }

    private static async Task<PaymentAuthorization?> LoadAsync(IQueryable<PaymentAuthorizationRow> query,
        CancellationToken ct)
    {
        var row = await query.AsNoTracking().FirstOrDefaultAsync(ct);
        return row is null
            ? null
            : PaymentAuthorization.Reconstitute(new PaymentState(row.Id, row.IdempotencyKey,
                row.Amount, row.PaymentMethodToken, row.Status, row.VoidIdempotencyKey, row.CaptureIdempotencyKey,
                row.CreatedAt));
    }
}
