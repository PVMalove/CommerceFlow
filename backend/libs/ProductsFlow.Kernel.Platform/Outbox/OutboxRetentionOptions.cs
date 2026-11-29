using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Kernel.Platform.Outbox;

/// <summary>
/// Параметры фоновой батчевой очистки (retention/pruning) обработанных записей
/// Transactional Outbox и долговечных служебных очередей (<c>FOR UPDATE SKIP LOCKED</c> / <c>READPAST</c>).
/// </summary>
public sealed class OutboxRetentionOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "OutboxRetention";

    /// <summary>
    /// Включает фоновую батчевую очистку обработанных записей.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Срок хранения опубликованных/обработанных записей в днях (по умолчанию 7 дней).
    /// </summary>
    [Range(1, 365)]
    public int RetentionDays { get; set; } = 7;

    /// <summary>
    /// Размер одного пакета удаления (<c>LIMIT</c> / <c>TOP</c>) для предотвращения длинных блокировок и пиков WAL.
    /// </summary>
    [Range(50, 10_000)]
    public int BatchSize { get; set; } = 1000;

    /// <summary>
    /// Максимальное число пакетов удаления за один плановый проход (защита от перегрузки I/O диска).
    /// </summary>
    [Range(1, 100)]
    public int MaxBatchesPerRun { get; set; } = 10;

    /// <summary>
    /// Интервал между запусками фоновой очистки в минутах (по умолчанию 15 минут).
    /// </summary>
    [Range(1, 1440)]
    public int IntervalMinutes { get; set; } = 15;
}
