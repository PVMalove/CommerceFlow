namespace ProductsFlow.Order.Infrastructure.Transactions;

internal sealed class OrderTransactionContext
{
    /// <summary>
    /// Контекст распределённой трассировки либо <c>null</c>.
    /// </summary>
    public string? TraceContext
    {
        get;
        set;
    }
}
