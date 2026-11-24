using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Snapshots;

namespace ProductsFlow.Order.Domain.Aggregates;

// Cart owns all changes to its lines; persistence and transaction boundaries belong to the caller.
/// <summary>
/// Корень агрегата корзины; управляет строками и их блокировками при оформлении.
/// </summary>
public sealed class Cart
{
    /// <summary>
    /// Код причины недоступности строки при частичном резервировании.
    /// </summary>
    public const string InsufficientStock = "insufficient_stock";

    private readonly List<CartLine> lines = [];

    /// <summary>
    /// Идентификатор корзины.
    /// </summary>
    public Guid Id
    {
        get;
    }

    /// <summary>
    /// Идентификатор пользователя.
    /// </summary>
    public Guid UserId
    {
        get;
    }

    /// <summary>
    /// Время создания записи с часовым поясом.
    /// </summary>
    public DateTimeOffset CreatedAt
    {
        get;
    }

    /// <summary>
    /// Строки агрегата, доступные только для чтения.
    /// </summary>
    public IReadOnlyList<CartLine> Lines => this.lines.AsReadOnly();

    /// <summary>
    /// Признак строк, закреплённых за активным оформлением заказа.
    /// </summary>
    public bool HasLockedLines => this.lines.Any(line => line.LockedByOrderId is not null);

    /// <summary>
    /// Инициализирует корзину без товарных строк.
    /// </summary>
    /// <param name="id">Идентификатор записи.</param>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="createdAt">Временная метка создания с часовым поясом.</param>
    private Cart(Guid id, Guid userId, DateTimeOffset createdAt)
    {
        Id = id;
        UserId = userId;
        CreatedAt = createdAt;
    }

    /// <summary>
    /// Создаёт пустую корзину для существующего идентификатора покупателя.
    /// </summary>
    /// <param name="id">Непустой идентификатор корзины.</param>
    /// <param name="userId">Непустой идентификатор покупателя.</param>
    /// <param name="createdAt">Время создания корзины.</param>
    /// <returns>Пустая корзина либо ошибка идентификаторов.</returns>
    public static Result<Cart, DomainError> Create(Guid id, Guid userId, DateTimeOffset createdAt) =>
        id == Guid.Empty || userId == Guid.Empty
            ? Result.Failure<Cart, DomainError>(CartErrors.InvalidIdentity())
            : new Cart(id, userId, createdAt);

    /// <summary>
    /// Восстанавливает агрегат из доверенного снимка без повторного создания событий.
    /// </summary>
    /// <param name="state">Доверенный снимок сохранённого состояния агрегата.</param>
    /// <returns>Восстановленный агрегат без накопленных событий прежних операций.</returns>
    public static Cart Reconstitute(CartState state)
    {
        var cart = new Cart(state.Id, state.UserId, state.CreatedAt);
        foreach (var line in state.Lines)
        {
            cart.lines.Add(new CartLine(line.Id, line.ProductId, line.Quantity, line.AddedAt, line.UnavailableReason)
                { LockedByOrderId = line.LockedByOrderId });
        }

        return cart;
    }

    /// <summary>
    /// Возвращает снимок состояния, необходимый для восстановления агрегата.
    /// </summary>
    /// <returns>Снимок текущих полей; его создание не очищает события.</returns>
    public CartState Snapshot() => new(Id, UserId, CreatedAt,
        this.lines.Select(line => new CartLineState(line.Id, line.ProductId, line.Quantity, line.AddedAt,
            line.LockedByOrderId, line.UnavailableReason)).ToArray());

    /// <summary>
    /// Добавляет товар в корзину или увеличивает количество свободной строки того же товара.
    /// </summary>
    /// <param name="lineId">Идентификатор строки корзины.</param>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="quantity">Количество единиц товара; положительное значение проверяется доменной операцией.</param>
    /// <param name="now">Текущее время для расчёта срока действия или готовности отправки.</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    /// <exception cref="OverflowException">Объединённое количество не помещается в <see cref="int"/>.</exception>
    public Result<CartLine, DomainError> AddLine(Guid lineId, Guid productId, int quantity, DateTimeOffset now)
    {
        if (quantity <= 0)
        {
            return Result.Failure<CartLine, DomainError>(CartErrors.InvalidQuantity());
        }

        var existing = this.lines.Find(line => line.ProductId == productId);
        if (existing is not null)
        {
            if (existing.LockedByOrderId is not null)
            {
                return Result.Failure<CartLine, DomainError>(CartErrors.LineLocked());
            }

            existing.Quantity = checked(existing.Quantity + quantity);
            return Result.Success<CartLine, DomainError>(existing);
        }

        var line = new CartLine(lineId, productId, quantity, now);
        this.lines.Add(line);
        return Result.Success<CartLine, DomainError>(line);
    }

    /// <summary>
    /// Заменяет количество свободной строки положительным значением.
    /// </summary>
    /// <param name="lineId">Идентификатор строки корзины.</param>
    /// <param name="quantity">Количество единиц товара; положительное значение проверяется доменной операцией.</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    public Result<CartLine, DomainError> UpdateLineQuantity(Guid lineId, int quantity)
    {
        if (quantity <= 0)
        {
            return Result.Failure<CartLine, DomainError>(CartErrors.InvalidQuantity());
        }

        var line = this.lines.Find(line => line.Id == lineId);
        if (line is null)
        {
            return Result.Failure<CartLine, DomainError>(CartErrors.LineNotFound());
        }

        if (line.LockedByOrderId is not null)
        {
            return Result.Failure<CartLine, DomainError>(CartErrors.LineLocked());
        }

        line.Quantity = quantity;
        return Result.Success<CartLine, DomainError>(line);
    }

    /// <summary>
    /// Удаляет свободную строку корзины; блокированная строка возвращает конфликт.
    /// </summary>
    /// <param name="lineId">Идентификатор строки корзины.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> RemoveLine(Guid lineId)
    {
        var line = this.lines.Find(line => line.Id == lineId);
        if (line is null)
        {
            return UnitResult.Failure(CartErrors.LineNotFound());
        }

        if (line.LockedByOrderId is not null)
        {
            return UnitResult.Failure(CartErrors.LineLocked());
        }

        this.lines.Remove(line);
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Закрепляет свободные строки корзины за заказом; существующая блокировка возвращает конфликт.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> LockForCheckout(Guid orderId)
    {
        if (HasLockedLines)
        {
            return UnitResult.Failure(CartErrors.CheckoutAlreadyInProgress());
        }

        foreach (var line in this.lines)
        {
            line.LockedByOrderId = orderId;
        }

        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Снимает блокировку только со строк, закреплённых за указанным заказом.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    public void UnlockAll(Guid orderId)
    {
        foreach (var line in this.lines.Where(line => line.LockedByOrderId == orderId))
        {
            line.LockedByOrderId = null;
        }
    }

    /// <summary>
    /// Удаляет подтверждённые строки заказа, а неподтверждённые разблокирует с причиной отсутствия товара.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="confirmedProductIds">Множество товаров, для которых резерв подтверждён.</param>
    public void ResolvePartialReservation(Guid orderId, IReadOnlySet<Guid> confirmedProductIds)
    {
        foreach (var line in this.lines.Where(line => line.LockedByOrderId == orderId).ToList())
        {
            if (confirmedProductIds.Contains(line.ProductId))
            {
                this.lines.Remove(line);
            }
            else
            {
                line.LockedByOrderId = null;
                line.UnavailableReason = InsufficientStock;
            }
        }
    }

    /// <summary>
    /// Возвращает строки заказа в корзину, объединяя только свободные строки того же товара.
    /// </summary>
    /// <param name="lines">Снимок товарных строк для операции.</param>
    /// <param name="reason">Причина освобождения резерва или возврата товаров.</param>
    /// <param name="now">Текущее время для расчёта срока действия или готовности отправки.</param>
    /// <exception cref="OverflowException">Объединённое количество не помещается в <see cref="int"/>.</exception>
    public void ReturnOrderLines(IEnumerable<OrderLine> lines, string reason, DateTimeOffset now)
    {
        foreach (var orderLine in lines)
        {
            var existing = this.lines.Find(line => line.ProductId == orderLine.ProductId);
            if (existing is null)
            {
                this.lines.Add(new CartLine(orderLine.Id, orderLine.ProductId, orderLine.Quantity, now, reason));
            }
            else if (existing.LockedByOrderId is null)
            {
                existing.Quantity = checked(existing.Quantity + orderLine.Quantity);
                existing.UnavailableReason = reason;
            }
        }
    }
}
