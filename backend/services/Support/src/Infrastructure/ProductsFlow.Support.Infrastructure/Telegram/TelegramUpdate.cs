using System.Text.Json.Serialization;

namespace ProductsFlow.Support.Infrastructure.Telegram;

internal sealed record TelegramUpdate(
    [property: JsonPropertyName("update_id")]
    long UpdateId,
    TelegramUpdate.TelegramMessage? Message)
{
    internal sealed record TelegramMessage(
        [property: JsonPropertyName("message_id")]
        long MessageId,
        TelegramChat Chat,
        string? Text,
        TelegramVoice? Voice);

    internal sealed record TelegramChat(long Id, string Type);

    internal sealed record TelegramVoice(
        [property: JsonPropertyName("file_id")]
        string FileId,
        [property: JsonPropertyName("file_size")]
        long? FileSize,
        int Duration);
}
