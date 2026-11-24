using CSharpFunctionalExtensions;

namespace ProductsFlow.Kernel.Domain.Abstractions;

/// <summary>
/// Базовый корень агрегата для Event Sourcing, наследующий семантику идентичности от <see cref="Entity{TId}"/>.
/// Использует ленивые буферы событий, чтобы чтение истории не аллоцировало лишних списков.
/// </summary>
/// <typeparam name="TId">Тип идентификатора агрегата.</typeparam>
/// <typeparam name="TEvent">Базовый тип доменного события агрегата.</typeparam>
public abstract class EventSourcedAggregate<TId, TEvent> : Entity<TId>
    where TId : IComparable<TId>
    where TEvent : IDomainEvent
{
    private List<TEvent>? changesBuffer;
    private List<TEvent>? integrationEventsBuffer;

    /// <summary>
    /// Инициализирует базовый агрегат заданным идентификатором.
    /// </summary>
    /// <param name="id">Непустой идентификатор агрегата.</param>
    protected EventSourcedAggregate(TId id) : base(id)
    {
    }

    /// <summary>
    /// Число применённых событий потока, включая ещё не сохранённые изменения.
    /// </summary>
    public long Version
    {
        get;
        private set;
    }

    /// <summary>
    /// Последняя сохранённая в event store версия, с которой сравнивается поток при оптимистичной проверке append.
    /// </summary>
    public long ExpectedVersion
    {
        get;
        private set;
    }

    /// <summary>
    /// Несохранённые доменные события для записи в event store; чтение и выдача интеграционных событий не очищают буфер.
    /// </summary>
    public IReadOnlyList<TEvent> Changes =>
        this.changesBuffer is null || this.changesBuffer.Count == 0
            ? Array.Empty<TEvent>()
            : this.changesBuffer.AsReadOnly();

    /// <summary>
    /// Накопленные интеграционные события для outbox; чтение не очищает буфер.
    /// </summary>
    public IReadOnlyList<TEvent> Events =>
        this.integrationEventsBuffer is null || this.integrationEventsBuffer.Count == 0
            ? Array.Empty<TEvent>()
            : this.integrationEventsBuffer.AsReadOnly();

    /// <summary>
    /// Возвращает накопленные интеграционные события и очищает только их буфер, сохраняя <see cref="Changes"/> для записи истории.
    /// </summary>
    /// <returns>Снимок интеграционных событий либо пустой массив.</returns>
    public IReadOnlyList<TEvent> PullEvents()
    {
        if (this.integrationEventsBuffer is null || this.integrationEventsBuffer.Count == 0)
        {
            return Array.Empty<TEvent>();
        }

        var drained = this.integrationEventsBuffer.ToArray();
        this.integrationEventsBuffer.Clear();
        return drained;
    }

    /// <summary>
    /// Подтверждает добавление всех изменений в текущую транзакцию, обновляя <see cref="ExpectedVersion"/> и очищая буферы.
    /// </summary>
    /// <param name="persistedVersion">Версия потока, подтверждённая хранилищем событий.</param>
    /// <exception cref="InvalidOperationException">Переданная версия не совпадает с текущей <see cref="Version"/> агрегата.</exception>
    public void AcceptChanges(long persistedVersion)
    {
        if (persistedVersion != Version)
        {
            throw new InvalidOperationException("The persisted version differs from the aggregate version.");
        }

        ExpectedVersion = Version;
        this.changesBuffer?.Clear();
        this.integrationEventsBuffer?.Clear();
    }

    /// <summary>
    /// Применяет новое доменное событие к состоянию, увеличивает версию потока и помещает событие в буферы сохранения.
    /// </summary>
    /// <param name="domainEvent">Новое доменное событие.</param>
    /// <param name="publishToOutbox">Признак помещения события в буфер интеграционной публикации.</param>
    protected void Raise(TEvent domainEvent, bool publishToOutbox = true)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        Apply(domainEvent);
        Version = checked(Version + 1);

        this.changesBuffer ??= new List<TEvent>(2);
        this.changesBuffer.Add(domainEvent);

        if (publishToOutbox)
        {
            this.integrationEventsBuffer ??= new List<TEvent>(2);
            this.integrationEventsBuffer.Add(domainEvent);
        }
    }

    /// <summary>
    /// Восстанавливает состояние агрегата из упорядоченной истории событий без помещения их в буферы новых изменений.
    /// </summary>
    /// <param name="history">Упорядоченный список сохранённых событий потока.</param>
    protected void ReplayHistory(IReadOnlyList<TEvent> history)
    {
        ArgumentNullException.ThrowIfNull(history);

        for (var index = 0; index < history.Count; index++)
        {
            Apply(history[index]);
            Version = checked(Version + 1);
        }

        ExpectedVersion = Version;
    }

    /// <summary>
    /// Применяет одно событие к внутреннему состоянию агрегата без побочных эффектов.
    /// </summary>
    /// <param name="domainEvent">Событие потока.</param>
    protected abstract void Apply(TEvent domainEvent);
}
