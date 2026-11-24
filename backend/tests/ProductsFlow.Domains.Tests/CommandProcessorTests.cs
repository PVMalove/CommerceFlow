using System.Text.Json;
using ProductsFlow.Kernel.Platform;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: CommandProcessor.
/// </summary>
public class CommandProcessorTests
{
    private sealed class Transaction(bool claimed) : ICommandTransaction, ICommandTransactionFactory
    {
        /// <summary>
        /// Признак фиксации тестовой транзакции.
        /// </summary>
        public bool Committed
        {
            get;
            private set;
        }

        /// <summary>
        /// Признак освобождения тестового ресурса.
        /// </summary>
        public bool Disposed
        {
            get;
            private set;
        }

        /// <summary>
        /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
        /// </summary>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
        public Task<ICommandTransaction> BeginAsync(CancellationToken cancellationToken) =>
            Task.FromResult<ICommandTransaction>(this);

        /// <summary>
        /// Пытается зарегистрировать сообщение для однократной обработки в текущей транзакции.
        /// </summary>
        /// <param name="command">Конверт команды с ключами корреляции и дедупликации.</param>
        /// <param name="traceContext">Контекст трассировки; <c>null</c> означает его отсутствие.</param>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — <c>true</c> при вставке новой записи; <c>false</c>, если идентификатор уже зарегистрирован.</returns>
        public Task<bool> TryClaimAsync(CommandEnvelope command, string? traceContext,
            CancellationToken cancellationToken) => Task.FromResult(claimed);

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
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private static CommandEnvelope Command()
    {
        using var doc = JsonDocument.Parse("{}");
        return new(Guid.NewGuid(), "test.v1", Guid.NewGuid(), "correlation", doc.RootElement.Clone());
    }

    /// <summary>
    /// Проверяет пропуск обработчика дубликата с фиксацией транзакции inbox.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task DuplicateSkipsHandlerAndStillCommitsClaimTransactionAsync()
    {
        var transaction = new Transaction(false);
        var called = false;
        await new CommandProcessor(transaction).ProcessAsync(Command(), null, (_, _, _) =>
        {
            called = true;
            return Task.CompletedTask;
        });
        Assert.False(called);
        Assert.True(transaction.Committed);
        Assert.True(transaction.Disposed);
    }

    /// <summary>
    /// Проверяет освобождение транзакции без фиксации при отказе обработчика.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task HandlerFailureDoesNotCommitAndDisposesTransactionAsync()
    {
        var transaction = new Transaction(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new CommandProcessor(transaction).ProcessAsync(Command(), null,
                (_, _, _) => throw new InvalidOperationException()));
        Assert.False(transaction.Committed);
        Assert.True(transaction.Disposed);
    }

    private sealed class Delivery(params string?[] deathQueueNames) : IIncomingDelivery
    {
        /// <summary>
        /// Имена очередей из заголовка x-death для определения следующего этапа повтора.
        /// </summary>
        public IReadOnlyList<string?> DeathQueueNames => deathQueueNames;

        /// <summary>
        /// Признак подтверждения тестовой доставки.
        /// </summary>
        public bool Acknowledged
        {
            get;
            private set;
        }

        /// <summary>
        /// Признак отклонения тестовой доставки.
        /// </summary>
        public bool Rejected
        {
            get;
            private set;
        }

        /// <summary>
        /// Подтверждает доставку после успешной обработки или подтверждённой публикации повтора.
        /// </summary>
        /// <param name="ct">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
        public Task AckAsync(CancellationToken ct)
        {
            Acknowledged = true;
            return Task.CompletedTask;
        }

        /// <summary>
        /// Отклоняет доставку без возврата в исходную очередь, позволяя брокеру применить dead-letter-маршрут.
        /// </summary>
        /// <param name="ct">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
        public Task RejectWithoutRequeueAsync(CancellationToken ct)
        {
            Rejected = true;
            return Task.CompletedTask;
        }
    }

    private sealed class Retry(bool confirmed) : IRetryPublisher
    {
        /// <summary>
        /// Очередь, выбранная для повторной публикации.
        /// </summary>
        public string? Queue
        {
            get;
            private set;
        }

        /// <summary>
        /// Публикует сообщение и возвращает подтверждение транспорта.
        /// </summary>
        /// <param name="delivery">Исходная доставка с историей повторов.</param>
        /// <param name="queueName">Имя очереди назначения.</param>
        /// <param name="ct">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — <c>true</c> после подтверждённой отправки; <c>false</c> при неподтверждённой или немаршрутизируемой публикации.</returns>
        public Task<bool> PublishAsync(IIncomingDelivery delivery, string queueName, CancellationToken ct)
        {
            Queue = queueName;
            return Task.FromResult(confirmed);
        }
    }

    /// <summary>
    /// Проверяет подтверждение неуспешной доставки только после подтверждённой отправки повтора.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task FailedHandlerAcknowledgesOnlyConfirmedRetryAsync()
    {
        var delivery = new Delivery();
        var retry = new Retry(false);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new MessageConsumer(retry).ProcessAsync(delivery, ["q.retry.5s"],
                _ => throw new InvalidOperationException()));
        Assert.False(delivery.Acknowledged);
        Assert.False(delivery.Rejected);
        Assert.Equal("q.retry.5s", retry.Queue);
        var confirmed = new Retry(true);
        await new MessageConsumer(confirmed).ProcessAsync(delivery, ["q.retry.5s"],
            _ => throw new InvalidOperationException());
        Assert.True(delivery.Acknowledged);
    }

    /// <summary>
    /// Проверяет отклонение доставки без requeue после исчерпания повторов.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task ExhaustedRetriesRejectForDeadLetteringAsync()
    {
        var delivery = new Delivery("q.retry.5s");
        var retry = new Retry(true);
        await new MessageConsumer(retry).ProcessAsync(delivery, ["q.retry.5s"],
            _ => throw new InvalidOperationException());
        Assert.True(delivery.Rejected);
        Assert.False(delivery.Acknowledged);
        Assert.Null(retry.Queue);
    }
}
