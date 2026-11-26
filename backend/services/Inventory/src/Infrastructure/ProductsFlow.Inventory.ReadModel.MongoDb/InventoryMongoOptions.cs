using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Inventory.ReadModel.MongoDb;

/// <summary>
/// Параметры подключения и имён коллекций документной Read-Model БД MongoDB для микросервиса Inventory.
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
}
