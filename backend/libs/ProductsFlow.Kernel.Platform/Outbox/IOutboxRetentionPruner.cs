namespace ProductsFlow.Kernel.Platform.Outbox;

/// <summary>
/// Порт батчевой очистки устаревших обработанных записей Transactional Outbox или служебной очереди
/// без блокировки активных записей (<c>FOR UPDATE SKIP LOCKED</c> / <c>WITH (ROWLOCK, READPAST)</c>).
/// </summary>
public interface IOutboxRetentionPruner
{
    /// <summary>
    /// Логическое имя очищаемой таблицы/очереди для логов и OpenTelemetry-метрик.
    /// </summary>
    string TargetName { get; }

    /// <summary>
    /// Удаляет до <paramref name="batchSize"/> уже обработанных/опубликованных записей старше <paramref name="olderThanUtc"/>.
    /// </summary>
    /// <param name="olderThanUtc">Верхняя граница времени обработки (UTC).</param>
    /// <param name="batchSize">Максимальный размер одного пакета удаления.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Фактическое число удалённых строк.</returns>
    Task<int> PruneAsync(
        DateTimeOffset olderThanUtc,
        int batchSize,
        CancellationToken cancellationToken = default);
}
