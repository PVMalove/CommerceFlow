namespace ProductsFlow.Order.Infrastructure.Persistence.Models;

internal sealed class OrderSagaTransitionRow
{
    /// <summary>
    /// Идентификатор записи.
    /// </summary>
    public long Id
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор заказа.
    /// </summary>
    public Guid OrderId
    {
        get;
        set;
    }

    /// <summary>
    /// Сохранённое строковое имя этапа саги.
    /// </summary>
    public string SagaStep
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Текущее состояние жизненного цикла.
    /// </summary>
    public string Status
    {
        get;
        set;
    } = null!;
}
