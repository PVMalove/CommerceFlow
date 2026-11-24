namespace ProductsFlow.Order.Contracts.Sagas;

/// <summary>
/// Операции участников саги оформления заказа.
/// </summary>
public enum OrderSagaCommandKind
{
    /// <summary>
    /// Создать резерв товаров.
    /// </summary>
    ReserveInventory,

    /// <summary>
    /// Авторизовать сумму доступных товаров.
    /// </summary>
    AuthorizePayment,

    /// <summary>
    /// Выделить зарезервированные товары.
    /// </summary>
    AllocateInventory,

    /// <summary>
    /// Списать авторизованную сумму.
    /// </summary>
    CapturePayment,

    /// <summary>
    /// Освободить резерв или выделенные товары.
    /// </summary>
    ReleaseInventory,

    /// <summary>
    /// Отменить авторизацию.
    /// </summary>
    VoidPayment,

    /// <summary>
    /// Сверить неизвестный результат списания.
    /// </summary>
    ReconcileCapture,
}
