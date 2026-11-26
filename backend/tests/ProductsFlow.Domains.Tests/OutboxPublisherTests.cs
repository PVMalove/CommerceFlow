using ProductsFlow.Kernel.Platform;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: OutboxPublisher.
/// </summary>
public class OutboxPublisherTests
{
    private sealed class Transaction : IOutboxTransaction, IOutboxTransactionFactory
    {
        /// <summary>
        /// Сохранённые тестовым адаптером записи.
        /// </summary>
        public List<OutboxMessage> Saved
        {
            get;
        } = [];

        /// <summary>
        /// Признак фиксации тестовой транзакции.
        /// </summary>
        public bool Committed
        {
            get;
            private set;
        }

        /// <summary>
        /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
        /// </summary>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
        public Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IOutboxTransaction>(this);

        /// <summary>
        /// Блокирует готовые к отправке записи outbox, пропуская записи других обработчиков.
        /// </summary>
        /// <param name="limit">Максимальное количество записей в странице или пакете.</param>
        /// <param name="now">Текущее время для расчёта срока действия или готовности отправки.</param>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — снимок найденных записей; пустая коллекция, если подходящих записей нет.</returns>
        public Task<IReadOnlyList<OutboxMessage>> ClaimUnpublishedAsync(int limit, DateTimeOffset now,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<OutboxMessage>>([
            new(1, "Test", Guid.NewGuid(), "test.v1", new Dictionary<string, object?>(), now)
        ]);

        /// <summary>
        /// Сохраняет результат отправки в тестовой транзакции.
        /// </summary>
        /// <param name="message">Исходящее событие либо запись outbox.</param>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
        public Task SaveAsync(OutboxMessage message, CancellationToken cancellationToken)
        {
            Saved.Add(message);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Фиксирует изменения текущей транзакции.
        /// </summary>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            Committed = true;
            return Task.CompletedTask;
        }

        /// <summary>
        /// Освобождает принадлежащие экземпляру ресурсы.
        /// </summary>
        /// <returns>Задача <see cref="ValueTask"/>, которая завершается после выполнения операции.</returns>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Transport(bool confirm) : IOutboxTransport
    {
        /// <summary>
        /// Публикует сообщение и возвращает подтверждение транспорта.
        /// </summary>
        /// <param name="message">Исходящее событие либо запись outbox.</param>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — <c>true</c> после подтверждённой отправки; <c>false</c> при неподтверждённой или немаршрутизируемой публикации.</returns>
        public Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken) =>
            Task.FromResult(confirm);
    }

    /// <summary>
    /// Проверяет сохранение результата отправки только после подтверждения транспорта.
    /// </summary>
    /// <param name="confirmed">Набор подтверждённых товаров.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublishesOnlyAfterConfirmationOtherwiseSchedulesRetryAsync(bool confirmed)
    {
        var transaction = new Transaction();
        await new OutboxPublisher(transaction, new Transport(confirmed), TimeProvider.System).RunOnceAsync();
        var saved = Assert.Single(transaction.Saved);
        Assert.True(transaction.Committed);
        Assert.Equal(confirmed, saved.PublishedAt.HasValue);
        Assert.Equal(confirmed ? 0 : 1, saved.Attempts);
        Assert.Equal(!confirmed, saved.NextAttemptAt.HasValue);
    }

    /// <summary>Арендованный пакет завершается одной записью без открытия долгой транзакции.</summary>
    [Fact]
    public async Task CompletesLeasedBatchAfterPublishingAsync()
    {
        var leases = new LeasedTransactions();
        var publisher = new OutboxPublisher(leases, new Transport(true), TimeProvider.System);
        Assert.Equal(2, await publisher.RunBatchAsync());
        Assert.Equal(0, await publisher.RunBatchAsync());
        Assert.Equal(2, Assert.Single(leases.Completed).Count);
        Assert.All(leases.Completed[0], message => Assert.NotNull(message.PublishedAt));
    }

    private sealed class LeasedTransactions : IOutboxTransactionFactory, ILeasedOutbox
    {
        private Guid lease;

        public List<IReadOnlyList<OutboxMessage>> Completed
        {
            get;
        } = [];

        public Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A leased outbox must not open a long transaction.");

        public Task<IReadOnlyList<OutboxMessage>> ClaimAsync(int limit, DateTimeOffset now, Guid leaseId,
            DateTimeOffset leaseUntil, CancellationToken cancellationToken)
        {
            Assert.True(leaseUntil > now);
            if (lease != Guid.Empty)
            {
                return Task.FromResult<IReadOnlyList<OutboxMessage>>([]);
            }

            lease = leaseId;
            return Task.FromResult<IReadOnlyList<OutboxMessage>>([
                new(1, "Test", Guid.NewGuid(), "test.v1", new Dictionary<string, object?>(), now),
                new(2, "Test", Guid.NewGuid(), "test.v1", new Dictionary<string, object?>(), now)
            ]);
        }

        public Task CompleteAsync(Guid leaseId, IReadOnlyList<OutboxMessage> messages,
            CancellationToken cancellationToken)
        {
            Assert.Equal(lease, leaseId);
            Completed.Add(messages);
            return Task.CompletedTask;
        }
    }
}
