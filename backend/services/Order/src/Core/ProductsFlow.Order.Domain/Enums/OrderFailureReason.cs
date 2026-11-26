using System.Diagnostics.CodeAnalysis;
using ProductsFlow.Kernel.Domain.Primitives;

namespace ProductsFlow.Order.Domain.Enums;

/// <summary>
/// Smart Enum причин неуспешного завершения, отмены или истечения заказа с устойчивыми кодами контракта
/// и бизнес-признаками компенсации (кэшируется в <c>FrozenDictionary</c> через <see cref="Enumeration"/>).
/// </summary>
public sealed class OrderFailureReason : Enumeration
{
    /// <summary>
    /// Ни один товар корзины не был подтверждён складом при резервировании.
    /// </summary>
    public static readonly OrderFailureReason NoItemsAvailable =
        new(1, "NO_ITEMS_AVAILABLE", requiresCompensation: false, isCustomerInitiated: false);

    /// <summary>
    /// Платёжный провайдер отклонил авторизацию суммы заказа.
    /// </summary>
    public static readonly OrderFailureReason PaymentDeclined =
        new(2, "PAYMENT_DECLINED", requiresCompensation: true, isCustomerInitiated: false);

    /// <summary>
    /// Истёк таймаут ожидания авторизации платежа.
    /// </summary>
    public static readonly OrderFailureReason PaymentTimedOut =
        new(3, "PAYMENT_TIMED_OUT", requiresCompensation: true, isCustomerInitiated: false);

    /// <summary>
    /// Заказ отменён покупателем до начала списания средств.
    /// </summary>
    public static readonly OrderFailureReason CancelledByCustomer =
        new(4, "CANCELLED_BY_CUSTOMER", requiresCompensation: true, isCustomerInitiated: true);

    /// <summary>
    /// Истёк срок удержания складского резерва до завершения оформления.
    /// </summary>
    public static readonly OrderFailureReason ReservationExpired =
        new(5, "RESERVATION_EXPIRED", requiresCompensation: false, isCustomerInitiated: false);

    private OrderFailureReason(int id, string name, bool requiresCompensation, bool isCustomerInitiated)
        : base(id, name)
    {
        RequiresCompensation = requiresCompensation;
        IsCustomerInitiated = isCustomerInitiated;
    }

    /// <summary>
    /// Признак того, что данная причина обычно требует компенсационных команд саги.
    /// </summary>
    public bool RequiresCompensation
    {
        get;
    }

    /// <summary>
    /// Признак того, что завершение инициировано самим покупателем.
    /// </summary>
    public bool IsCustomerInitiated
    {
        get;
    }

    /// <summary>
    /// Возвращает все зарегистрированные причины завершения заказа.
    /// </summary>
    /// <returns>Неизменяемый список всех элементов <see cref="OrderFailureReason"/>.</returns>
    public static IReadOnlyList<OrderFailureReason> All => GetAll<OrderFailureReason>();

    /// <summary>
    /// Выполняет поиск причины завершения заказа по строковому коду без исключений.
    /// </summary>
    /// <param name="name">Строковый код причины (например, <c>PAYMENT_DECLINED</c>).</param>
    /// <param name="reason">Найденная причина либо <c>null</c>.</param>
    /// <returns><c>true</c>, если код известен домену; иначе <c>false</c>.</returns>
    public static bool TryFromName(string? name, [NotNullWhen(true)] out OrderFailureReason? reason) =>
        TryFromName<OrderFailureReason>(name, out reason);
}
