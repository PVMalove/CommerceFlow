using System.Text;
using System.Text.Json;
using ProductsFlow.Kernel.Platform;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: CommandEnvelope.
/// </summary>
public class CommandEnvelopeTests
{
    /// <summary>
    /// Проверяет сериализацию конверта и соответствие свойствам AMQP.
    /// </summary>
    [Fact]
    public void EnvelopeRoundTripsAndValidatesAmqpProperties()
    {
        using var payload = JsonDocument.Parse("{\"amount\":100}");
        var command = new CommandEnvelope(Guid.NewGuid(), "payment.authorize.v1", Guid.NewGuid(), "order-id",
            payload.RootElement.Clone());
        var decoded = CommandEnvelope.Parse(command.Serialize(), command.CommandId.ToString(), command.CommandType);
        Assert.Equal(command.CommandId, decoded.CommandId);
        Assert.Equal(100, decoded.Payload.GetProperty("amount").GetInt32());
        Assert.Throws<FormatException>(() =>
            CommandEnvelope.Parse(command.Serialize(), Guid.NewGuid().ToString(), command.CommandType));
        Assert.Throws<FormatException>(() =>
            CommandEnvelope.Parse(command.Serialize(), command.CommandId.ToString(), "wrong"));
    }

    /// <summary>
    /// Проверяет отклонение повреждённых конвертов команд.
    /// </summary>
    /// <param name="raw">Строковое представление доменной ошибки.</param>
    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("not json")]
    public void RejectsMalformedEnvelopes(string raw) =>
        Assert.Throws<FormatException>(() => CommandEnvelope.Parse(Encoding.UTF8.GetBytes(raw), null, null));

    /// <summary>
    /// Проверяет выбор повтора по наиболее поздней известной очереди x-death.
    /// </summary>
    [Fact]
    public void RetryUsesMostAdvancedKnownDeathQueue()
    {
        string[] queues = ["consumer.retry.5s", "consumer.retry.30s", "consumer.retry.2m"];
        Assert.Equal(0, ConsumerRetry.NextStageIndex([], queues));
        Assert.Equal(2, ConsumerRetry.NextStageIndex([queues[1], "unrelated", queues[0]], queues));
        Assert.Equal(3, ConsumerRetry.NextStageIndex([queues[2]], queues));
    }
}
