namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>
/// Выбор этапа повтора по истории очередей доставки.
/// </summary>
public static class ConsumerRetry
{
    /// <summary>
    /// Упорядоченные имена этапов повторов: 5 секунд, 30 секунд и 2 минуты.
    /// </summary>
    public static readonly IReadOnlyList<string> Stages =
        Array.AsReadOnly(new[] { "retry.5s", "retry.30s", "retry.2m" });

    // x-death may contain entries unrelated to these retry queues or repeat a stage.
    /// <summary>
    /// Определяет следующий этап повтора по наиболее поздней известной очереди из x-death.
    /// </summary>
    /// <param name="deathQueueNames">Очереди из x-death; неизвестные имена игнорируются; <c>null</c> означает отсутствие значения.</param>
    /// <param name="stageQueueNames">Упорядоченные имена очередей повторов.</param>
    /// <returns>Индекс после самого позднего известного этапа; <c>0</c>, если известные повторы отсутствуют.</returns>
    public static int NextStageIndex(IEnumerable<string?> deathQueueNames, IReadOnlyList<string> stageQueueNames)
    {
        var highest = -1;
        foreach (var name in deathQueueNames)
        {
            for (var i = 0; i < stageQueueNames.Count; i++)
            {
                if (name == stageQueueNames[i] && i > highest)
                {
                    highest = i;
                }
            }
        }

        return highest + 1;
    }
}
