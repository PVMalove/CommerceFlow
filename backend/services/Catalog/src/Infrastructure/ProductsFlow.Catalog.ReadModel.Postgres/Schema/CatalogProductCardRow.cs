namespace ProductsFlow.Catalog.ReadModel.Postgres.Schema;

/// <summary>
/// Строка денормализованной таблицы <c>catalog_product_cards</c> в выделенной PostgreSQL Read-Model БД.
/// Используется EF Core для управления DDL-схемой и миграциями; горячие запросы чтения и проекции выполняются
/// напрямую через <c>NpgsqlDataSource</c> без <c>ChangeTracker</c>.
/// </summary>
public sealed class CatalogProductCardRow
{
    /// <summary>Tenant карточки. Существующие карточки без сопоставления остаются в карантине.</summary>
    public Guid? TenantId
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор товара (первичный ключ).
    /// </summary>
    public Guid ProductId
    {
        get;
        set;
    }

    /// <summary>
    /// Название товара (<c>Catalog</c>).
    /// </summary>
    public string Name
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Описание товара (<c>Catalog</c>).
    /// </summary>
    public string Description
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Точная цена товара (<c>NUMERIC(18, 2)</c>, <c>Catalog</c>).
    /// </summary>
    public decimal Price
    {
        get;
        set;
    }

    /// <summary>
    /// Категория товара (<c>Catalog</c>).
    /// </summary>
    public string Category
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Жизненный статус (<c>pending</c>, <c>active</c>, <c>inactive</c>, <c>deleted</c>).
    /// Статус <c>pending</c> используется для черновиков, если событие <c>Inventory</c> или <c>Order</c>
    /// пришло раньше <c>product.created.v2</c>.
    /// </summary>
    public string Status
    {
        get;
        set;
    } = "pending";

    /// <summary>
    /// Время создания товара в UTC (<c>Catalog</c>).
    /// </summary>
    public DateTimeOffset CreatedAtUtc
    {
        get;
        set;
    }

    /// <summary>
    /// Ключ изображения в S3/MinIO либо <c>null</c> (<c>Catalog</c>).
    /// </summary>
    public string? ImageS3Key
    {
        get;
        set;
    }

    /// <summary>
    /// Время последнего обновления изображения либо <c>null</c> (<c>Catalog</c>).
    /// </summary>
    public DateTimeOffset? ImageUpdatedAtUtc
    {
        get;
        set;
    }

    /// <summary>
    /// Идентификатор владельца (<c>Catalog</c> / <c>Identity</c>).
    /// </summary>
    public Guid OwnerId
    {
        get;
        set;
    }

    /// <summary>
    /// Роль владельца (<c>Identity</c>).
    /// </summary>
    public string OwnerRole
    {
        get;
        set;
    } = "user";

    /// <summary>
    /// Признак активности владельца (<c>Identity</c>).
    /// </summary>
    public bool OwnerIsActive
    {
        get;
        set;
    }

    /// <summary>
    /// Доступный к заказу остаток на складе (<c>Inventory</c>).
    /// </summary>
    public int AvailableStock
    {
        get;
        set;
    }

    /// <summary>
    /// Зарезервированный остаток под активные заказы (<c>Inventory</c>).
    /// </summary>
    public int ReservedStock
    {
        get;
        set;
    }

    /// <summary>
    /// Суммарное количество проданных единиц (<c>Order</c>).
    /// </summary>
    public long TotalSoldCount
    {
        get;
        set;
    }

    /// <summary>
    /// Время последней завершённой продажи либо <c>null</c> (<c>Order</c>).
    /// </summary>
    public DateTimeOffset? LastSoldAtUtc
    {
        get;
        set;
    }

    /// <summary>
    /// Независимый watermark ревизии <c>Catalog</c>.
    /// </summary>
    public int CatalogSearchRevision
    {
        get;
        set;
    }

    /// <summary>
    /// Независимый watermark версии <c>Identity</c>.
    /// </summary>
    public long OwnerProjectionVersion
    {
        get;
        set;
    }

    /// <summary>
    /// Независимый watermark версии <c>Inventory</c>.
    /// </summary>
    public long InventoryProjectionVersion
    {
        get;
        set;
    }

    /// <summary>
    /// Независимый watermark версии <c>Order</c>.
    /// </summary>
    public long OrderProjectionVersion
    {
        get;
        set;
    }

    /// <summary>Граница истории продаж без сохранённых идентификаторов при обновлении старой витрины.</summary>
    public long LegacyOrderCutoff
    {
        get;
        set;
    }
}

/// <summary>
/// Журнал идемпотентности для событий проекции Read-Model БД (<c>processed_read_model_events</c>).
/// </summary>
public sealed class ProcessedReadModelEventRow
{
    /// <summary>
    /// Глобальный идентификатор события из брокера.
    /// </summary>
    public Guid EventId
    {
        get;
        set;
    }

    /// <summary>
    /// Источник события (<c>catalog</c>, <c>identity</c>, <c>inventory</c>, <c>order</c>).
    /// </summary>
    public string Source
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Время фиксации обработки в UTC.
    /// </summary>
    public DateTimeOffset ProcessedAtUtc
    {
        get;
        set;
    }
}
