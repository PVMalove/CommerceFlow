namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;

/// <summary>
/// Запись журнала аудита товара в MS SQL Server (<c>dbo.product_audit</c>).
/// </summary>
public sealed class SqlServerProductAuditRow
{
    /// <summary>
    /// Автоинкрементный идентификатор записи аудита.
    /// </summary>
    public long Id
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор товара (сохраняется даже после удаления карточки).
    /// </summary>
    public Guid ProductId
    {
        get;
        set;
    }

    /// <summary>
    /// Строковый идентификатор инициатора операции либо <c>null</c>.
    /// </summary>
    public string? ActorUserId
    {
        get;
        set;
    }

    /// <summary>
    /// Код действия аудита (<c>created</c>, <c>updated</c>, <c>deleted</c> и т.д.).
    /// </summary>
    public string Action
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Человекочитаемое описание изменений.
    /// </summary>
    public string Description
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Время записи аудита в UTC.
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
