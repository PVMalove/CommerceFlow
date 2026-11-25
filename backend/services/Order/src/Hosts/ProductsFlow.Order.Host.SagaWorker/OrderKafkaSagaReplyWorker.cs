using Confluent.Kafka;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Order.Messaging.Kafka;

namespace ProductsFlow.Order.Host.SagaWorker;

/// <summary>
/// Фоновый консьюмер Apache Kafka для ответов участников саги (<c>productsflow.order.saga.replies.v1</c>).
/// Использует <c>CooperativeSticky</c>, <c>ReadCommitted</c>, ручное сохранение/фиксацию offset строго после БД/DLQ
/// и немедленный <c>consumer.Close()</c> при graceful shutdown для быстрой передачи партиций соседним подам.
/// </summary>
/// <param name="processor">Процессор декодирования и DLQ-изоляции сообщений Kafka.</param>
/// <param name="replyHandler">Маршрутизатор валидных ответов в CQRS-команды саги.</param>
/// <param name="kafkaOptionsMonitor">Настройки подключения и топиков Apache Kafka.</param>
/// <param name="workerOptionsMonitor">Настройки включения и таймаута чтения консьюмера.</param>
/// <param name="logger">Журнал жизненного цикла консьюмера.</param>
public sealed class OrderKafkaSagaReplyWorker(
    OrderKafkaReplyProcessor processor,
    OrderSagaKafkaReplyHandler replyHandler,
    IOptionsMonitor<OrderKafkaOptions> kafkaOptionsMonitor,
    IOptionsMonitor<OrderSagaWorkerOptions> workerOptionsMonitor,
    ILogger<OrderKafkaSagaReplyWorker> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!workerOptionsMonitor.CurrentValue.EnableKafkaReplyConsumer)
        {
            return;
        }

        var kafkaOptions = kafkaOptionsMonitor.CurrentValue;
        using var consumer = new ConsumerBuilder<string, byte[]>(
            OrderKafkaConfigFactory.CreateConsumerConfig(kafkaOptions)).Build();

        consumer.Subscribe(kafkaOptions.SagaRepliesTopic);
        OrderSagaWorkerLog.KafkaConsumerSubscribed(logger, kafkaOptions.SagaRepliesTopic, kafkaOptions.ConsumerGroupId);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ConsumeOneAsync(consumer, kafkaOptions.SagaRepliesTopic, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    OrderSagaWorkerLog.ConsumeLoopError(logger, exception);
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                }
            }
        }
        finally
        {
            consumer.Close();
            OrderSagaWorkerLog.KafkaConsumerClosed(logger);
        }
    }

    /// <summary>
    /// Читает и обрабатывает одно сообщение из <paramref name="consumer"/>, фиксируя offset вручную строго после успешной обработки или DLQ.
    /// </summary>
    /// <param name="consumer">Экземпляр консьюмера Kafka (реальный или тестовый).</param>
    /// <param name="sourceTopic">Имя топика ответов саги.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>true</c>, если сообщение было получено и его offset зафиксирован; <c>false</c> при пустом опросе.</returns>
    internal async Task<bool> ConsumeOneAsync(
        IConsumer<string, byte[]> consumer,
        string sourceTopic,
        CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromMilliseconds(workerOptionsMonitor.CurrentValue.KafkaConsumeTimeoutMilliseconds);
        var result = consumer.Consume(timeout);
        if (result is null || result.IsPartitionEOF)
        {
            return false;
        }

        var committed = await processor.ProcessAsync(sourceTopic, result.Message, replyHandler, cancellationToken);
        if (committed)
        {
            consumer.StoreOffset(result);
            consumer.Commit(result);
        }

        return committed;
    }
}
