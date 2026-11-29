using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Errors;
using ProductsFlow.Order.Domain.Snapshots;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Aggregates;

// Cart owns all changes to its lines; persistence and transaction boundaries belong to the caller.
/// <summary>
/// Корень state-based агрегата серверной корзины на базе <see cref="Entity{TId}"/>.
/// Управляет товарными строками, блокировками на время оформления заказа и возвратом строк при компенсации саги.
/// </summary>
public sealed class Cart : Entity<CartId>
{
    /// <summary>
    /// Устойчивый код причины недоступности строки при частичном резервировании склада.
    /// </summary>
    public const string InsufficientStock = "insufficient_stock";

    private readonly List<CartLine> lines = [];

    private Cart(CartId id, CustomerId userId, DateTimeOffset createdAtUtc, Guid? version = null)
        : base(id)
    {
        UserId = userId;
        CreatedAtUtc = createdAtUtc.ToUniversalTime();
        Version = version is { } existing && existing != Guid.Empty ? existing : Guid.NewGuid();
    }

    /// <summary>
    /// Непрозрачный UUID версии состояния корзины; обновляется при каждой мутации состава или блокировок.
    /// </summary>
    public Guid Version
    {
        get;
        private set;
    }

    /// <summary>
    /// Строго типизированный идентификатор покупателя.
    /// </summary>
    public CustomerId UserId
    {
        get;
    }

    /// <summary>
    /// Явно зафиксированное время создания корзины в UTC.
    /// </summary>
    public DateTimeOffset CreatedAtUtc
    {
        get;
    }

    /// <summary>
    /// Строки корзины, доступные только для чтения.
    /// </summary>
    public IReadOnlyList<CartLine> Lines => lines.AsReadOnly();

    /// <summary>
    /// Признак наличия строк, закреплённых за активным оформлением заказа.
    /// </summary>
    public bool HasLockedLines => lines.Any(line => line.LockedByOrderId is not null);

    /// <summary>
    /// Создаёт пустую корзину с проверкой идентификаторов и явного времени создания.
    /// </summary>
    /// <param name="id">Непустой идентификатор корзины.</param>
    /// <param name="userId">Непустой идентификатор покупателя.</param>
    /// <param name="createdAtUtc">Явное время создания корзины (не <c>default</c>).</param>
    /// <returns>Пустая корзина либо доменная ошибка валидации.</returns>
    public static Result<Cart, DomainError> Create(CartId id, CustomerId userId, DateTimeOffset createdAtUtc)
    {
        if (id.IsEmpty || userId.IsEmpty)
        {
            return Result.Failure<Cart, DomainError>(CartErrors.InvalidIdentity());
        }

        if (createdAtUtc == default)
        {
            return Result.Failure<Cart, DomainError>(CartErrors.InvalidTimestamp());
        }

        return Result.Success<Cart, DomainError>(new Cart(id, userId, createdAtUtc));
    }

    /// <summary>
    /// Восстанавливает корзину из доверенного снимка PostgreSQL.
    /// </summary>
    /// <param name="state">Доверенный снимок сохранённого состояния корзины.</param>
    /// <returns>Восстановленный агрегат корзины.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="state"/> равен <c>null</c>.</exception>
    public static Cart Reconstitute(CartState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var cart = new Cart(state.Id, state.UserId, state.CreatedAtUtc, state.Version);
        for (var index = 0; index < state.Lines.Count; index++)
        {
            var line = state.Lines[index];
            cart.lines.Add(new CartLine(line.Id, line.ProductId, line.Quantity, line.AddedAtUtc, line.UnavailableReason)
            {
                LockedByOrderId = line.LockedByOrderId
            });
        }

        return cart;
    }

    /// <summary>
    /// Возвращает неизменяемый снимок состояния корзины для сохранения в PostgreSQL.
    /// </summary>
    /// <returns>Снимок текущих полей и строк корзины.</returns>
    public CartState Snapshot() => new(
        Id,
        UserId,
        CreatedAtUtc,
        lines.Select(line => new CartLineState(
            line.Id,
            line.ProductId,
            line.Quantity,
            line.AddedAtUtc,
            line.LockedByOrderId,
            line.UnavailableReason)).ToArray(),
        Version);

    /// <summary>
    /// Добавляет товар в корзину либо увеличивает количество свободной строки того же товара.
    /// </summary>
    /// <param name="lineId">Непустой идентификатор новой строки.</param>
    /// <param name="productId">Непустой идентификатор товара.</param>
    /// <param name="quantity">Положительное количество единиц товара.</param>
    /// <param name="occurredAtUtc">Явное время добавления строки (не <c>default</c>).</param>
    /// <returns>Добавленная или обновлённая строка либо доменная ошибка.</returns>
    public Result<CartLine, DomainError> AddLine(
        CartLineId lineId,
        ProductId productId,
        LineQuantity quantity,
        DateTimeOffset occurredAtUtc)
    {
        if (lineId.IsEmpty || productId.IsEmpty)
        {
            return Result.Failure<CartLine, DomainError>(CartErrors.InvalidIdentity());
        }

        if (quantity.IsEmpty)
        {
            return Result.Failure<CartLine, DomainError>(CartErrors.InvalidQuantity());
        }

        if (occurredAtUtc == default)
        {
            return Result.Failure<CartLine, DomainError>(CartErrors.InvalidTimestamp());
        }

        var existing = lines.Find(line => line.ProductId == productId);
        if (existing is not null)
        {
            if (existing.LockedByOrderId is not null)
            {
                return Result.Failure<CartLine, DomainError>(CartErrors.LineLocked());
            }

            var mergedQuantity = existing.Quantity.Add(quantity);
            if (mergedQuantity.IsFailure)
            {
                return Result.Failure<CartLine, DomainError>(CartErrors.QuantityOverflow());
            }

            existing.Quantity = mergedQuantity.Value;
            BumpVersion();
            return Result.Success<CartLine, DomainError>(existing);
        }

        var line = new CartLine(lineId, productId, quantity, occurredAtUtc);
        lines.Add(line);
        BumpVersion();
        return Result.Success<CartLine, DomainError>(line);
    }

    /// <summary>
    /// Заменяет количество свободной строки корзины положительным значением.
    /// </summary>
    /// <param name="lineId">Идентификатор строки корзины.</param>
    /// <param name="quantity">Новое положительное количество единиц товара.</param>
    /// <returns>Обновлённая строка либо доменная ошибка.</returns>
    public Result<CartLine, DomainError> UpdateLineQuantity(CartLineId lineId, LineQuantity quantity)
    {
        if (quantity.IsEmpty)
        {
            return Result.Failure<CartLine, DomainError>(CartErrors.InvalidQuantity());
        }

        var line = lines.Find(item => item.Id == lineId);
        if (line is null)
        {
            return Result.Failure<CartLine, DomainError>(CartErrors.LineNotFound());
        }

        if (line.LockedByOrderId is not null)
        {
            return Result.Failure<CartLine, DomainError>(CartErrors.LineLocked());
        }

        if (line.Quantity != quantity)
        {
            line.Quantity = quantity;
            BumpVersion();
        }

        return Result.Success<CartLine, DomainError>(line);
    }

    /// <summary>
    /// Удаляет свободную строку корзины; заблокированная строка возвращает конфликт.
    /// </summary>
    /// <param name="lineId">Идентификатор строки корзины.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние корзины не меняется.</returns>
    public UnitResult<DomainError> RemoveLine(CartLineId lineId)
    {
        var line = lines.Find(item => item.Id == lineId);
        if (line is null)
        {
            return UnitResult.Failure(CartErrors.LineNotFound());
        }

        if (line.LockedByOrderId is not null)
        {
            return UnitResult.Failure(CartErrors.LineLocked());
        }

        lines.Remove(line);
        BumpVersion();
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Закрепляет все свободные строки корзины за указанным заказом; при наличии активной блокировки возвращает конфликт.
    /// </summary>
    /// <param name="orderId">Непустой идентификатор оформляемого заказа.</param>
    /// <returns>Успех либо доменная ошибка.</returns>
    public UnitResult<DomainError> LockForCheckout(OrderId orderId)
    {
        if (orderId.IsEmpty)
        {
            return UnitResult.Failure(CartErrors.InvalidIdentity());
        }

        if (HasLockedLines)
        {
            return UnitResult.Failure(CartErrors.CheckoutAlreadyInProgress());
        }

        for (var index = 0; index < lines.Count; index++)
        {
            lines[index].LockedByOrderId = orderId;
        }

        if (lines.Count > 0)
        {
            BumpVersion();
        }

        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Снимает блокировку только со строк, закреплённых за указанным заказом.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    public void UnlockAll(OrderId orderId)
    {
        var changed = false;
        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].LockedByOrderId == orderId)
            {
                lines[index].LockedByOrderId = null;
                changed = true;
            }
        }

        if (changed)
        {
            BumpVersion();
        }
    }

    /// <summary>
    /// Удаляет подтверждённые складом строки указанного заказа, а неподтверждённые разблокирует с причиной <see cref="InsufficientStock"/>.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="confirmedProductIds">Множество товаров, подтверждённых резервированием.</param>
    /// <exception cref="ArgumentNullException"><paramref name="confirmedProductIds"/> равен <c>null</c>.</exception>
    public void ResolvePartialReservation(OrderId orderId, IReadOnlySet<ProductId> confirmedProductIds)
    {
        ArgumentNullException.ThrowIfNull(confirmedProductIds);

        var changed = false;
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            var line = lines[index];
            if (line.LockedByOrderId != orderId)
            {
                continue;
            }

            changed = true;
            if (confirmedProductIds.Contains(line.ProductId))
            {
                lines.RemoveAt(index);
            }
            else
            {
                line.LockedByOrderId = null;
                line.UnavailableReason = InsufficientStock;
            }
        }

        if (changed)
        {
            BumpVersion();
        }
    }

    /// <summary>
    /// Возвращает строки отменённого/неудавшегося заказа в корзину, объединяя только свободные строки того же товара.
    /// </summary>
    /// <param name="returnedLines">Возвращаемые строки заказа.</param>
    /// <param name="reason">Непустая причина возврата (например, <c>PAYMENT_DECLINED</c>).</param>
    /// <param name="occurredAtUtc">Явное время операции возврата (не <c>default</c>).</param>
    /// <returns>Успех либо ошибка невалидной метки времени / переполнения количества.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="returnedLines"/> равен <c>null</c>.</exception>
    public UnitResult<DomainError> ReturnOrderLines(
        IEnumerable<OrderLine> returnedLines,
        string reason,
        DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(returnedLines);

        if (occurredAtUtc == default)
        {
            return UnitResult.Failure(CartErrors.InvalidTimestamp());
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return UnitResult.Failure(CartErrors.InvalidIdentity());
        }

        var snapshot = returnedLines.ToList();

        // Сначала проверяем все суммы на переполнение, чтобы при отказе корзина осталась без частичной мутации.
        for (var index = 0; index < snapshot.Count; index++)
        {
            var orderLine = snapshot[index];
            var existing = lines.Find(line => line.ProductId == orderLine.ProductId);
            if (existing is { LockedByOrderId: null } && existing.Quantity.Add(orderLine.Quantity).IsFailure)
            {
                return UnitResult.Failure(CartErrors.QuantityOverflow());
            }
        }

        var changed = false;
        for (var index = 0; index < snapshot.Count; index++)
        {
            var orderLine = snapshot[index];
            var existing = lines.Find(line => line.ProductId == orderLine.ProductId);
            if (existing is null)
            {
                var cartLineId = CartLineId.Create(orderLine.Id.Value).Value;
                lines.Add(new CartLine(cartLineId, orderLine.ProductId, orderLine.Quantity, occurredAtUtc, reason));
                changed = true;
            }
            else if (existing.LockedByOrderId is null)
            {
                existing.Quantity = existing.Quantity.Add(orderLine.Quantity).Value;
                existing.UnavailableReason = reason;
                changed = true;
            }
        }

        if (changed)
        {
            BumpVersion();
        }

        return UnitResult.Success<DomainError>();
    }

    private void BumpVersion() => Version = Guid.NewGuid();
}
