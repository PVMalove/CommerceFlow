namespace ProductsFlow.Catalog.Infrastructure;

/// <summary>
/// Контекст инициатора и трассировки, изолированный DI-областью unit of work.
/// </summary>
public sealed class CatalogOperationContext
{
    /// <summary>
    /// Проверенный идентификатор инициатора либо <c>null</c> для фоновой операции.
    /// </summary>
    public Guid? ActorUserId
    {
        get;
        internal set;
    }

    /// <summary>
    /// Сериализованный контекст трассировки либо <c>null</c>.
    /// </summary>
    public string? TraceContext
    {
        get;
        internal set;
    }
}
