using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Inventory.ReadModel.MongoDb;

/// <summary>
/// Параметры подключения, пула соединений и имён коллекций документной Read-Model БД MongoDB для микросервиса Inventory.
/// </summary>
public sealed class InventoryMongoOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "InventoryMongo";

    /// <summary>
    /// Строка подключения MongoDB (никогда не логируется).
    /// </summary>
    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// Имя базы данных Read-Model в MongoDB.
    /// </summary>
    [Required]
    public string DatabaseName { get; set; } = "productsflow_inventory_read";

    /// <summary>
    /// Имя коллекции проекций складских остатков по товарам.
    /// </summary>
    [Required]
    public string StockCollectionName { get; set; } = "inventory_stock_views";

    /// <summary>
    /// Имя коллекции карточек резервов заказов со встроенными позициями <c>lines</c>.
    /// </summary>
    [Required]
    public string ReservationCollectionName { get; set; } = "inventory_reservation_views";

    /// <summary>
    /// Таймаут подключения и выбора сервера MongoDB в секундах.
    /// </summary>
    [Range(1, 60)]
    public int ServerSelectionTimeoutSeconds { get; set; } = 5;

    /// <summary>
    /// Максимальный размер пула соединений MongoDB (по умолчанию 100).
    /// </summary>
    [Range(1, 500)]
    public int MaxConnectionPoolSize { get; set; } = 100;

    /// <summary>
    /// Минимальный размер прогретого пула соединений MongoDB (по умолчанию 5).
    /// </summary>
    [Range(0, 100)]
    public int MinConnectionPoolSize { get; set; } = 5;

    /// <summary>
    /// Таймаут установки TCP-соединения с узлом MongoDB в секундах (по умолчанию 5).
    /// </summary>
    [Range(1, 60)]
    public int ConnectTimeoutSeconds { get; set; } = 5;

    /// <summary>
    /// Таймаут чтения/записи сокета MongoDB в секундах (по умолчанию 15).
    /// </summary>
    [Range(1, 120)]
    public int SocketTimeoutSeconds { get; set; } = 15;
}
