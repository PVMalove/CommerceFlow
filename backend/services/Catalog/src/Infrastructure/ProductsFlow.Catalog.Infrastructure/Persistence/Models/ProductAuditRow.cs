namespace ProductsFlow.Catalog.Infrastructure.Persistence.Models;

/// <summary>
/// История изменений товара без внешнего ключа на удаляемую запись.
/// </summary>
internal sealed class ProductAuditRow
{
    /// <summary>
    /// Порядковый номер записи аудита.
    /// </summary>
    public long Id
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор товара, сохраняемый после его удаления.
    /// </summary>
    public Guid ProductId
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор инициатора либо <c>null</c>.
    /// </summary>
    public string? ActorUserId
    {
        get;
        set;
    }

    /// <summary>
    /// Имя действия аудита.
    /// </summary>
    public string Action
    {
        get;
        set;
    } = "";

    /// <summary>
    /// Описание изменений.
    /// </summary>
    public string Description
    {
        get;
        set;
    } = "";

    /// <summary>
    /// Время изменения в UTC.
    /// </summary>
    public DateTimeOffset CreatedAt
    {
        get;
        set;
    }

    /// <summary>Tenant ресурса. Пустое значение допускается у архивных записей до backfill.</summary>
    public Guid? TenantId
    {
        get;
        set;
    }
}
