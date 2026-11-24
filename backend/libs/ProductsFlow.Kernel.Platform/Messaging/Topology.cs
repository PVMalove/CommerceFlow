namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>
/// Объявление очередей событий и команд ProductsFlow с маршрутами повторов.
/// </summary>
public static class Topology
{
    /// <summary>
    /// Имена очередей повторов и задержки их TTL в миллисекундах: 5000, 30000 и 120000.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, int> DefaultRetryStages = new Dictionary<string, int>
    {
        ["retry.5s"] = 5000,
        ["retry.30s"] = 30000,
        ["retry.2m"] = 120000
    };

    /// <summary>
    /// Создаёт очередь событий с подписками, повторами и маршрутом неуспешных доставок.
    /// </summary>
    /// <param name="channel">Канал объявления топологии брокера.</param>
    /// <param name="serviceName">Имя сервиса для формирования стандартного имени очереди.</param>
    /// <param name="queueName">Имя очереди; <c>null</c> выбирает стандартное имя, если это предусмотрено сигнатурой.</param>
    /// <param name="routingKeys">Шаблоны подписки; <c>null</c> выбирает стандартные события пользователей.</param>
    /// <param name="retryStages">Имена этапов и задержки в миллисекундах; <c>null</c> выбирает стандартные задержки.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — имя объявленной основной очереди событий.</returns>
    public static async Task<string> DeclareEventsAsync(ITopologyChannel channel, string serviceName,
        string? queueName = null, IEnumerable<string>? routingKeys = null,
        IReadOnlyDictionary<string, int>? retryStages = null, CancellationToken cancellationToken = default)
    {
        var name = queueName ?? $"{serviceName}.user-events";
        await channel.DeclareExchangeAsync(Outbox.Outbox.EventsExchange, ExchangeKind.Topic, true, cancellationToken);
        await DeclareBaseAsync(channel, name, cancellationToken);
        foreach (var key in routingKeys ?? ["user.*.v1"])
        {
            await channel.BindQueueAsync(name, Outbox.Outbox.EventsExchange, key, cancellationToken);
        }

        await DeclareRetriesAndDeadLetterAsync(channel, name, retryStages ?? DefaultRetryStages, cancellationToken);
        return name;
    }

    /// <summary>
    /// Создаёт очередь команды, маршруты повторов и очередь неуспешных доставок.
    /// </summary>
    /// <param name="channel">Канал объявления топологии брокера.</param>
    /// <param name="commandType">Версионированный тип команды.</param>
    /// <param name="retryStages">Имена этапов и задержки в миллисекундах; <c>null</c> выбирает стандартные задержки.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — имя объявленной очереди команд.</returns>
    public static async Task<string> DeclareCommandAsync(ITopologyChannel channel, string commandType,
        IReadOnlyDictionary<string, int>? retryStages = null, CancellationToken cancellationToken = default)
    {
        var name = $"commands.{commandType}";
        await channel.DeclareExchangeAsync(Outbox.Outbox.CommandsExchange, ExchangeKind.Topic, true, cancellationToken);
        await DeclareBaseAsync(channel, name, cancellationToken);
        await channel.BindQueueAsync(name, Outbox.Outbox.CommandsExchange, commandType, cancellationToken);
        await DeclareRetriesAndDeadLetterAsync(channel, name, retryStages ?? DefaultRetryStages, cancellationToken);
        return name;
    }

    private static async Task DeclareBaseAsync(ITopologyChannel channel, string name, CancellationToken ct)
    {
        await channel.DeclareExchangeAsync(Outbox.Outbox.DeadLetterExchange, ExchangeKind.Direct, true, ct);
        await channel.DeclareQueueAsync(name, true,
            new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum", ["x-dead-letter-exchange"] = Outbox.Outbox.DeadLetterExchange,
                ["x-dead-letter-routing-key"] = name
            }, ct);
    }

    private static async Task DeclareRetriesAndDeadLetterAsync(ITopologyChannel channel, string name,
        IReadOnlyDictionary<string, int> retryStages, CancellationToken ct)
    {
        foreach (var (stage, ttl) in retryStages)
        {
            await channel.DeclareQueueAsync($"{name}.{stage}", true,
                new Dictionary<string, object?>
                    { ["x-dead-letter-exchange"] = "", ["x-dead-letter-routing-key"] = name, ["x-message-ttl"] = ttl },
                ct);
        }

        var dlq = $"{name}.dlq";
        await channel.DeclareQueueAsync(dlq, true, new Dictionary<string, object?>(), ct);
        await channel.BindQueueAsync(dlq, Outbox.Outbox.DeadLetterExchange, name, ct);
    }
}
