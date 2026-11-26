using System.ComponentModel.DataAnnotations;
using ProductsFlow.Inventory.Domain.Enums;
using ProductsFlow.Messaging.Kafka.Configuration;
using ProductsFlow.Messaging.Kafka.Serialization;

namespace ProductsFlow.Inventory.Messaging.Kafka;

/// <summary>
/// Канонические топики Apache Kafka и правила партиционирования микросервиса Inventory.
/// </summary>
public static class InventoryKafkaTopics
{
    /// <summary>
    /// Топик доменных и интеграционных событий Inventory (<see cref="InventoryEventType.DefaultInventoryEventsTopic"/>).
    /// </summary>
    public const string InventoryEvents = InventoryEventType.DefaultInventoryEventsTopic;

    /// <summary>
    /// Топик входящих команд оркестратора саги Order.
    /// </summary>
    public const string OrderSagaCommands = "productsflow.order.saga.commands.v1";

    /// <summary>
    /// Топик исходящих ответов Inventory оркестратору саги Order.
    /// </summary>
    public const string OrderSagaReplies = "productsflow.order.saga.replies.v1";

    /// <summary>
    /// Формирует детерминированный ключ партиционирования по идентификатору агрегата (товара или заказа).
    /// </summary>
    /// <param name="aggregateId">Непустой идентификатор агрегата.</param>
    /// <returns>Строковое представление <see cref="Guid"/> в формате <c>D</c>.</returns>
    public static string FormatPartitionKey(Guid aggregateId)
    {
        if (aggregateId == Guid.Empty)
        {
            throw new ArgumentException("Aggregate identifier must not be empty.", nameof(aggregateId));
        }

        return aggregateId.ToString("D");
    }

    /// <summary>
    /// Возвращает имя DLQ-топика с суффиксом <see cref="KafkaHeaders.DeadLetterSuffix"/>.
    /// </summary>
    /// <param name="sourceTopic">Исходный топик.</param>
    /// <returns>Имя DLQ-топика.</returns>
    public static string DeadLetterTopic(string sourceTopic) =>
        KafkaHeaders.FormatDeadLetterTopic(sourceTopic);
}

/// <summary>
/// Параметры Apache Kafka микросервиса Inventory поверх платформенного <see cref="KafkaClientOptions"/>.
/// </summary>
public sealed class InventoryKafkaOptions : KafkaClientOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "InventoryKafka";

    /// <summary>
    /// Инициализирует параметры Kafka с идентификаторами клиента и consumer group сервиса Inventory.
    /// </summary>
    public InventoryKafkaOptions()
    {
        ClientId = "inventory-service";
        ConsumerGroupId = "inventory-read-model-projector";
    }

    /// <summary>
    /// Топик публикации доменных событий Inventory.
    /// </summary>
    [Required]
    public string InventoryEventsTopic { get; set; } = InventoryKafkaTopics.InventoryEvents;

    /// <summary>
    /// Топик входящих команд саги от Order.
    /// </summary>
    [Required]
    public string OrderSagaCommandsTopic { get; set; } = InventoryKafkaTopics.OrderSagaCommands;

    /// <summary>
    /// Топик исходящих ответов саги для Order.
    /// </summary>
    [Required]
    public string OrderSagaRepliesTopic { get; set; } = InventoryKafkaTopics.OrderSagaReplies;
}
