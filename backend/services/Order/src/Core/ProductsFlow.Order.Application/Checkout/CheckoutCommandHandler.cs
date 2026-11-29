using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Contracts.Sagas;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Services;
using ProductsFlow.Order.Domain.ValueObjects;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Оформляет серверную корзину и атомарно запускает оркестратор саги; повтор с тем же ключом не запрашивает цены заново.
/// Поддерживает как исторический REST checkout v1, так и строгий BFF checkout v2 (HMAC-SHA256 отпечаток,
/// 7-дневное окно повтора POST, сверка <c>cart_version</c> и подтверждённой суммы <c>expected_total</c>).
/// Сетевые запросы котировок в Catalog выполняются строго <b>вне</b> транзакции PostgreSQL,
/// чтобы не удерживать соединения пула и блокировки строк на время сетевого I/O.
/// </summary>
/// <param name="transactions">Фабрика общей транзакции checkout и outbox запуска саги.</param>
/// <param name="catalog">Источник авторитетных цен и доступности товара.</param>
/// <param name="mapper">Проектор агрегата <see cref="OrderAggregate"/> в <see cref="OrderView"/>.</param>
/// <param name="clock">Часы создания заказа и ключа идемпотентности.</param>
public sealed class CheckoutCommandHandler(
    ICheckoutTransactionFactory transactions,
    ICheckoutQuoteProvider catalog,
    OrderViewMapper mapper,
    TimeProvider clock)
    : ICommandHandler<CheckoutCommand, OrderView>,
      ICommandHandler<CheckoutVersionedCommand, CheckoutExecutionResult>
{
    private const int MaxCartDriftAttempts = 2;
    private const string CurrencyRub = "RUB";
    private static readonly TimeSpan PostReplayWindow = TimeSpan.FromDays(7);

    /// <summary>
    /// Читает снимок корзины и проверяет идемпотентность, запрашивает пакет авторитетных цен вне транзакции БД,
    /// затем атомарно блокирует корзину, сверяет неизменность состава и фиксирует заказ с постановкой <see cref="StartOrderSaga"/>.
    /// </summary>
    /// <param name="command">Покупатель, ключ оформления и токены каталога и PSP.</param>
    /// <param name="cancellationToken">Обязательный токен отмены транзакции и запросов цен.</param>
    /// <returns>Представление нового или ранее созданного заказа либо доменная/прикладная ошибка.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="command"/> равен <c>null</c>.</exception>
    /// <exception cref="InvalidOperationException">Сохранённый ключ идемпотентности ссылается на отсутствующий заказ.</exception>
    public async Task<Result<OrderView, DomainError>> Handle(
        CheckoutCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.IsStrictVersionedCheckout)
        {
            var strictResult = await HandleStrictV2Async(command, cancellationToken);
            return strictResult.IsSuccess
                ? Result.Success<OrderView, DomainError>(strictResult.Value.Order)
                : Result.Failure<OrderView, DomainError>(strictResult.Error);
        }

        return await HandleLegacyV1Async(command, cancellationToken);
    }

    /// <summary>
    /// Выполняет строгое оформление заказа BFF v2 с возвратом признака идемпотентного повтора.
    /// </summary>
    /// <param name="command">Строгая команда checkout v2 с подтверждённой версией корзины и суммой.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Созданный или повторно возвращённый заказ с флагом <c>Replayed</c>, либо доменная/прикладная ошибка.</returns>
    public Task<Result<CheckoutExecutionResult, DomainError>> Handle(
        CheckoutVersionedCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var mapped = new CheckoutCommand(
            command.Actor,
            command.IdempotencyKey,
            command.BearerToken,
            command.PaymentMethodToken,
            command.CartVersion,
            command.ExpectedTotalKopecks,
            command.ExpectedCurrency,
            command.TenantId);
        return HandleStrictV2Async(mapped, cancellationToken);
    }

    private async Task<Result<CheckoutExecutionResult, DomainError>> HandleStrictV2Async(
        CheckoutCommand command,
        CancellationToken cancellationToken)
    {
        if (command.Actor is null
            || command.Actor.Id == Guid.Empty
            || string.IsNullOrWhiteSpace(command.IdempotencyKey)
            || !Guid.TryParse(command.IdempotencyKey.Trim(), out var keyUuid)
            || keyUuid == Guid.Empty
            || string.IsNullOrWhiteSpace(command.BearerToken)
            || string.IsNullOrWhiteSpace(command.PaymentMethodToken)
            || command.CartVersion is not { } expectedCartVersion
            || expectedCartVersion == Guid.Empty
            || command.ExpectedTotalKopecks is not { } expectedTotalKopecks
            || expectedTotalKopecks <= 0
            || !string.Equals(command.ExpectedCurrency?.Trim(), CurrencyRub, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.InvalidCheckoutRequest());
        }

        var normalizedKey = keyUuid.ToString("D");
        var normalizedTenant = string.IsNullOrWhiteSpace(command.TenantId) ? null : command.TenantId.Trim();
        var fingerprintV2 = CheckoutFingerprintV2.Compute(
            expectedCartVersion,
            expectedTotalKopecks,
            CurrencyRub,
            command.PaymentMethodToken,
            normalizedTenant);

        // Фаза 1: короткое чтение — СНАЧАЛА проверяем ключ идемпотентности (до чтения корзины и Catalog).
        IReadOnlyList<CheckoutQuoteItem> snapshotItems;
        await using (var readTransaction = await transactions.BeginAsync(cancellationToken))
        {
            var fastReplay = await TryResolveStrictIdempotencyAsync(
                readTransaction,
                command.Actor.Id,
                keyUuid,
                normalizedKey,
                fingerprintV2,
                normalizedTenant,
                cancellationToken);
            if (fastReplay.HasValue)
            {
                return fastReplay.Value;
            }

            var cart = await readTransaction.Carts.GetForUserAsync(command.Actor.Id, cancellationToken);
            if (cart is null || cart.Version != expectedCartVersion)
            {
                return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.CartVersionConflict());
            }

            if (cart.Lines.Count == 0)
            {
                return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.EmptyCart());
            }

            if (cart.HasLockedLines)
            {
                return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.LineLocked());
            }

            var items = new CheckoutQuoteItem[cart.Lines.Count];
            for (var index = 0; index < cart.Lines.Count; index++)
            {
                var line = cart.Lines[index];
                items[index] = new CheckoutQuoteItem(line.ProductId.Value, line.Quantity.Value);
            }

            snapshotItems = items;
        }

        // Фаза 2: пакетный сетевой запрос цен в Catalog строго ВНЕ транзакции БД.
        var quotesResult = await catalog.GetUnitPricesKopecksAsync(
            snapshotItems,
            command.BearerToken,
            cancellationToken);
        if (quotesResult.IsFailure)
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(quotesResult.Error);
        }

        var quotes = quotesResult.Value;
        long quotedTotal = 0;
        foreach (var item in snapshotItems)
        {
            if (!quotes.TryGetValue(item.ProductId, out var unitPriceKopecks)
                || unitPriceKopecks is <= 0 or > int.MaxValue)
            {
                return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.InvalidCheckoutQuote());
            }

            try
            {
                checked
                {
                    quotedTotal += (long)unitPriceKopecks * item.Quantity;
                }
            }
            catch (OverflowException)
            {
                return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.InvalidCheckoutQuote());
            }
        }

        if (quotedTotal != expectedTotalKopecks)
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.CheckoutTotalChanged());
        }

        // Фаза 3: короткая атомарная write-транзакция без сетевых вызовов.
        await using var writeTransaction = await transactions.BeginAsync(cancellationToken);

        var lockedReplay = await TryResolveStrictIdempotencyAsync(
            writeTransaction,
            command.Actor.Id,
            keyUuid,
            normalizedKey,
            fingerprintV2,
            normalizedTenant,
            cancellationToken);
        if (lockedReplay.HasValue)
        {
            return lockedReplay.Value;
        }

        var lockedCart = await writeTransaction.Carts.GetLockedForUserAsync(command.Actor.Id, cancellationToken);
        if (lockedCart is null || lockedCart.Version != expectedCartVersion)
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.CartVersionConflict());
        }

        if (lockedCart.Lines.Count == 0)
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.EmptyCart());
        }

        if (lockedCart.HasLockedLines)
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.LineLocked());
        }

        var lockedFingerprintV1 = CheckoutFingerprint.Compute(lockedCart.Lines);
        var lines = new List<OrderLine>(lockedCart.Lines.Count);
        foreach (var line in lockedCart.Lines)
        {
            if (!quotes.TryGetValue(line.ProductId.Value, out var unitPriceKopecks)
                || unitPriceKopecks is <= 0 or > int.MaxValue)
            {
                return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.InvalidCheckoutQuote());
            }

            var orderLine = OrderLine.CreateFromKopecks(
                Guid.NewGuid(),
                line.ProductId.Value,
                line.Quantity.Value,
                unitPriceKopecks);
            if (orderLine.IsFailure)
            {
                return Result.Failure<CheckoutExecutionResult, DomainError>(orderLine.Error);
            }

            lines.Add(orderLine.Value);
        }

        var now = clock.GetUtcNow();
        var customerId = CustomerId.Create(command.Actor.Id);
        if (customerId.IsFailure)
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.InvalidCheckoutRequest());
        }

        var created = OrderAggregate.Create(OrderId.NewId(), customerId.Value, lines, now);
        if (created.IsFailure)
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(created.Error);
        }

        var order = created.Value;
        var authorizationAmount = order.AuthorizationAmountKopecks();
        if (authorizationAmount.IsFailure)
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(authorizationAmount.Error);
        }

        if (authorizationAmount.Value != expectedTotalKopecks)
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.CheckoutTotalChanged());
        }

        var locked = lockedCart.LockForCheckout(order.Id);
        if (locked.IsFailure)
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(locked.Error);
        }

        await writeTransaction.Orders.SaveAsync(order, cancellationToken);
        await writeTransaction.IdempotencyKeys.SaveAsync(
            new IdempotencyKeyRecord(
                command.Actor.Id,
                normalizedKey,
                lockedFingerprintV1,
                order.Id.Value,
                now,
                KeyUuid: keyUuid,
                FingerprintFormat: CheckoutFingerprintV2.FormatVersion,
                RequestFingerprintV2: fingerprintV2,
                FingerprintKeyVersion: CheckoutFingerprintV2.DefaultKeyVersion,
                TenantId: normalizedTenant),
            cancellationToken);
        await writeTransaction.Carts.SaveAsync(lockedCart, cancellationToken);
        await writeTransaction.EnqueueSagaAsync(
            new StartOrderSaga(
                order.Id.Value,
                lines.Select(line => new OrderSagaLine(
                    line.ProductId.Value,
                    line.Quantity.Value,
                    line.UnitPriceKopecks().Value)).ToArray(),
                command.PaymentMethodToken),
            cancellationToken);
        await writeTransaction.CommitAsync(cancellationToken);

        return Result.Success<CheckoutExecutionResult, DomainError>(
            new CheckoutExecutionResult(mapper.Map(order), Replayed: false));
    }

    private async Task<Result<CheckoutExecutionResult, DomainError>?> TryResolveStrictIdempotencyAsync(
        ICheckoutTransaction transaction,
        Guid userId,
        Guid keyUuid,
        string normalizedKey,
        string fingerprintV2,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        var existing = await transaction.IdempotencyKeys.GetByUuidAsync(userId, keyUuid, cancellationToken)
            ?? await transaction.IdempotencyKeys.GetAsync(userId, normalizedKey, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        if (existing.CompactedAt is not null || now - existing.CreatedAt > PostReplayWindow)
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.IdempotencyKeyExpired());
        }

        if (existing.FingerprintFormat != CheckoutFingerprintV2.FormatVersion
            || !string.Equals(existing.TenantId ?? string.Empty, tenantId ?? string.Empty, StringComparison.Ordinal)
            || !CheckoutFingerprintV2.EqualsConstantTime(existing.RequestFingerprintV2, fingerprintV2))
        {
            return Result.Failure<CheckoutExecutionResult, DomainError>(CheckoutErrors.IdempotencyKeyConflict());
        }

        var previous = await transaction.Orders.GetByIdAsync(existing.OrderId, cancellationToken)
                       ?? throw new InvalidOperationException(
                           "The checkout idempotency key refers to a missing order.");
        return Result.Success<CheckoutExecutionResult, DomainError>(
            new CheckoutExecutionResult(mapper.Map(previous), Replayed: true));
    }

    private async Task<Result<OrderView, DomainError>> HandleLegacyV1Async(
        CheckoutCommand command,
        CancellationToken cancellationToken)
    {
        if (command.Actor is null
            || command.Actor.Id == Guid.Empty
            || string.IsNullOrWhiteSpace(command.IdempotencyKey)
            || string.IsNullOrWhiteSpace(command.BearerToken)
            || string.IsNullOrWhiteSpace(command.PaymentMethodToken))
        {
            return Result.Failure<OrderView, DomainError>(CheckoutErrors.InvalidCheckoutRequest());
        }

        for (var attempt = 0; attempt < MaxCartDriftAttempts; attempt++)
        {
            // Фаза 1: короткое чтение корзины и проверка идемпотентности; транзакция закрывается ДО обращения к Catalog.
            IReadOnlyList<CheckoutQuoteItem> snapshotItems;
            string initialFingerprint;
            await using (var readTransaction = await transactions.BeginAsync(cancellationToken))
            {
                var cart = await readTransaction.Carts.GetForUserAsync(command.Actor.Id, cancellationToken);
                if (cart is null || cart.Lines.Count == 0)
                {
                    return Result.Failure<OrderView, DomainError>(CheckoutErrors.EmptyCart());
                }

                initialFingerprint = CheckoutFingerprint.Compute(cart.Lines);
                var replay = await TryResolveIdempotencyAsync(
                    readTransaction,
                    command.Actor.Id,
                    command.IdempotencyKey,
                    initialFingerprint,
                    cancellationToken);
                if (replay.HasValue)
                {
                    return replay.Value;
                }

                if (cart.HasLockedLines)
                {
                    return Result.Failure<OrderView, DomainError>(CheckoutErrors.LineLocked());
                }

                var items = new CheckoutQuoteItem[cart.Lines.Count];
                for (var index = 0; index < cart.Lines.Count; index++)
                {
                    var line = cart.Lines[index];
                    items[index] = new CheckoutQuoteItem(line.ProductId.Value, line.Quantity.Value);
                }

                snapshotItems = items;
            }

            // Фаза 2: пакетный сетевой запрос цен в Catalog строго ВНЕ транзакции БД.
            var quotesResult = await catalog.GetUnitPricesKopecksAsync(
                snapshotItems,
                command.BearerToken,
                cancellationToken);
            if (quotesResult.IsFailure)
            {
                return Result.Failure<OrderView, DomainError>(quotesResult.Error);
            }

            var quotes = quotesResult.Value;
            foreach (var item in snapshotItems)
            {
                if (!quotes.TryGetValue(item.ProductId, out var unitPriceKopecks)
                    || unitPriceKopecks is <= 0 or > int.MaxValue)
                {
                    return Result.Failure<OrderView, DomainError>(CheckoutErrors.InvalidCheckoutQuote());
                }
            }

            // Фаза 3: короткая атомарная write-транзакция без сетевых вызовов.
            await using var writeTransaction = await transactions.BeginAsync(cancellationToken);
            var lockedCart = await writeTransaction.Carts.GetLockedForUserAsync(command.Actor.Id, cancellationToken);
            if (lockedCart is null || lockedCart.Lines.Count == 0)
            {
                return Result.Failure<OrderView, DomainError>(CheckoutErrors.EmptyCart());
            }

            var lockedFingerprint = CheckoutFingerprint.Compute(lockedCart.Lines);
            var lockedReplay = await TryResolveIdempotencyAsync(
                writeTransaction,
                command.Actor.Id,
                command.IdempotencyKey,
                lockedFingerprint,
                cancellationToken);
            if (lockedReplay.HasValue)
            {
                return lockedReplay.Value;
            }

            if (lockedCart.HasLockedLines)
            {
                return Result.Failure<OrderView, DomainError>(CheckoutErrors.LineLocked());
            }

            if (!string.Equals(lockedFingerprint, initialFingerprint, StringComparison.Ordinal))
            {
                if (attempt + 1 < MaxCartDriftAttempts)
                {
                    continue;
                }

                return Result.Failure<OrderView, DomainError>(CheckoutErrors.LineLocked());
            }

            var lines = new List<OrderLine>(lockedCart.Lines.Count);
            foreach (var line in lockedCart.Lines)
            {
                if (!quotes.TryGetValue(line.ProductId.Value, out var unitPriceKopecks)
                    || unitPriceKopecks is <= 0 or > int.MaxValue)
                {
                    return Result.Failure<OrderView, DomainError>(CheckoutErrors.InvalidCheckoutQuote());
                }

                var orderLine = OrderLine.CreateFromKopecks(
                    Guid.NewGuid(),
                    line.ProductId.Value,
                    line.Quantity.Value,
                    unitPriceKopecks);
                if (orderLine.IsFailure)
                {
                    return Result.Failure<OrderView, DomainError>(orderLine.Error);
                }

                lines.Add(orderLine.Value);
            }

            var now = clock.GetUtcNow();
            var customerId = CustomerId.Create(command.Actor.Id);
            if (customerId.IsFailure)
            {
                return Result.Failure<OrderView, DomainError>(CheckoutErrors.InvalidCheckoutRequest());
            }

            var created = OrderAggregate.Create(OrderId.NewId(), customerId.Value, lines, now);
            if (created.IsFailure)
            {
                return Result.Failure<OrderView, DomainError>(created.Error);
            }

            var order = created.Value;
            var authorizationAmount = order.AuthorizationAmountKopecks();
            if (authorizationAmount.IsFailure)
            {
                return Result.Failure<OrderView, DomainError>(authorizationAmount.Error);
            }

            var locked = lockedCart.LockForCheckout(order.Id);
            if (locked.IsFailure)
            {
                return Result.Failure<OrderView, DomainError>(locked.Error);
            }

            await writeTransaction.Orders.SaveAsync(order, cancellationToken);
            await writeTransaction.IdempotencyKeys.SaveAsync(
                new(command.Actor.Id, command.IdempotencyKey, lockedFingerprint, order.Id.Value, now),
                cancellationToken);
            await writeTransaction.Carts.SaveAsync(lockedCart, cancellationToken);
            await writeTransaction.EnqueueSagaAsync(
                new StartOrderSaga(
                    order.Id.Value,
                    lines.Select(line => new OrderSagaLine(
                        line.ProductId.Value,
                        line.Quantity.Value,
                        line.UnitPriceKopecks().Value)).ToArray(),
                    command.PaymentMethodToken),
                cancellationToken);
            await writeTransaction.CommitAsync(cancellationToken);
            return Result.Success<OrderView, DomainError>(mapper.Map(order));
        }

        return Result.Failure<OrderView, DomainError>(CheckoutErrors.LineLocked());
    }

    private async Task<Result<OrderView, DomainError>?> TryResolveIdempotencyAsync(
        ICheckoutTransaction transaction,
        Guid userId,
        string idempotencyKey,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var existing = await transaction.IdempotencyKeys.GetAsync(userId, idempotencyKey, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        if (existing.RequestFingerprint != fingerprint)
        {
            return Result.Failure<OrderView, DomainError>(CheckoutErrors.IdempotencyKeyConflict());
        }

        var previous = await transaction.Orders.GetByIdAsync(existing.OrderId, cancellationToken)
                       ?? throw new InvalidOperationException(
                           "The checkout idempotency key refers to a missing order.");
        return Result.Success<OrderView, DomainError>(mapper.Map(previous));
    }
}
