namespace ProductsFlow.Order.Infrastructure.Persistence.Models;

internal sealed class CartRow
{
    /// <summary>
    /// Идентификатор записи.
    /// </summary>
    public Guid Id
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор пользователя.
    /// </summary>
    public Guid UserId
    {
        get;
        set;
    }

    /// <summary>
    /// Время создания записи с часовым поясом.
    /// </summary>
    public DateTimeOffset CreatedAt
    {
        get;
        set;
    }

    /// <summary>
    /// Непрозрачная версия состояния корзины (обновляется при каждой мутации корзины).
    /// </summary>
    public Guid CartVersion
    {
        get;
        set;
    } = Guid.NewGuid();
}
