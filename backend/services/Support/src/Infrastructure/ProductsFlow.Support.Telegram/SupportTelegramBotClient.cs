using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Support.Application.Intakes;

namespace ProductsFlow.Support.Telegram;

/// <summary>
/// Входящее обновление Telegram Bot API (<c>getUpdates</c>).
/// </summary>
/// <param name="UpdateId">Монотонный идентификатор обновления.</param>
/// <param name="Message">Входящее сообщение пользователя, если присутствует.</param>
public sealed record TelegramBotUpdate(
    [property: JsonPropertyName("update_id")] long UpdateId,
    [property: JsonPropertyName("message")] TelegramBotMessage? Message);

/// <summary>
/// Сообщение Telegram из личного чата.
/// </summary>
/// <param name="MessageId">Идентификатор сообщения в чате.</param>
/// <param name="Chat">Описание чата.</param>
/// <param name="Text">Текстовое содержимое, если передано.</param>
/// <param name="Voice">Голосовое вложение, если передано.</param>
public sealed record TelegramBotMessage(
    [property: JsonPropertyName("message_id")] long MessageId,
    [property: JsonPropertyName("chat")] TelegramBotChat Chat,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("voice")] TelegramBotVoice? Voice);

/// <summary>
/// Описание Telegram-чата.
/// </summary>
/// <param name="Id">Идентификатор чата.</param>
/// <param name="Type">Тип чата (<c>private</c>, <c>group</c> и др.).</param>
public sealed record TelegramBotChat(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("type")] string Type);

/// <summary>
/// Описание голосового файла Telegram.
/// </summary>
/// <param name="FileId">Идентификатор файла для метода <c>getFile</c>.</param>
public sealed record TelegramBotVoice(
    [property: JsonPropertyName("file_id")] string FileId);

/// <summary>
/// Порт HTTP-клиента Telegram Bot API (используется только хостом <c>Host.TelegramWorker</c>).
/// </summary>
public interface ISupportTelegramBotClient
{
    /// <summary>
    /// Признак того, что задан непустой токен бота.
    /// </summary>
    bool IsEnabled { get; }

    /// <summary>
    /// Читает входящие обновления Telegram методом <c>getUpdates</c>.
    /// </summary>
    /// <param name="offset">Смещение последнего обработанного <c>update_id + 1</c>.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Массив входящих обновлений.</returns>
    Task<TelegramBotUpdate[]> GetUpdatesAsync(long offset, CancellationToken cancellationToken = default);

    /// <summary>
    /// Отправляет текстовое уведомление в чат <paramref name="chatId"/>.
    /// </summary>
    /// <param name="chatId">Идентификатор Telegram-чата.</param>
    /// <param name="text">Текст уведомления.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task SendMessageAsync(long chatId, string text, CancellationToken cancellationToken = default);

    /// <summary>
    /// Загружает голосовой файл Telegram с защитой от path traversal и превышения лимита размера.
    /// </summary>
    /// <param name="fileId">Идентификатор файла Telegram.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Поток в памяти либо <c>null</c> при недопустимом пути, 400/404 или превышении лимита.</returns>
    Task<MemoryStream?> DownloadFileAsync(string fileId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Типизированный HTTP-клиент Telegram Bot API с защитой от редиректов и path traversal.
/// </summary>
/// <param name="client">HTTP-клиент.</param>
/// <param name="options">Параметры Telegram Bot API.</param>
/// <param name="logger">Структурированный журнал.</param>
public sealed class HttpSupportTelegramBotClient(
    HttpClient client,
    IOptions<SupportTelegramOptions> options,
    ILogger<HttpSupportTelegramBotClient> logger) : ISupportTelegramBotClient
{
    /// <inheritdoc />
    public bool IsEnabled => !string.IsNullOrWhiteSpace(options.Value.BotToken);

    /// <inheritdoc />
    public Task<TelegramBotUpdate[]> GetUpdatesAsync(long offset, CancellationToken cancellationToken = default) =>
        SendAsync<TelegramBotUpdate[]>(
            "getUpdates",
            new
            {
                timeout = options.Value.PollingTimeoutSeconds,
                offset,
                allowed_updates = new[] { "message" }
            },
            cancellationToken);

    /// <inheritdoc />
    public Task SendMessageAsync(long chatId, string text, CancellationToken cancellationToken = default) =>
        SendAsync<JsonElement>("sendMessage", new { chat_id = chatId, text }, cancellationToken);

    /// <inheritdoc />
    public async Task<MemoryStream?> DownloadFileAsync(string fileId, CancellationToken cancellationToken = default)
    {
        using var download = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        download.CancelAfter(TimeSpan.FromSeconds(30));

        try
        {
            var file = await SendAsync<TelegramFile>("getFile", new { file_id = fileId }, download.Token);
            if (!IsSafeTelegramFilePath(file.Path))
            {
                SupportTelegramLog.UnsafeFilePathRejected(logger, file.Path ?? string.Empty);
                return null;
            }

            using var response = await client.GetAsync(
                $"file/bot{options.Value.BotToken}/{file.Path}",
                HttpCompletionOption.ResponseHeadersRead,
                download.Token);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(download.Token);
            return await SupportAudioUpload.ReadAsync(stream, download.Token);
        }
        catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    internal static bool IsSafeTelegramFilePath(string? path) =>
        !string.IsNullOrEmpty(path) && !path.Split('/').Any(segment =>
            segment is "." or ".." or "" || !segment.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.'));

    private async Task<T> SendAsync<T>(string method, object payload, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync($"bot{options.Value.BotToken}/{method}", payload, cancellationToken);
        response.EnsureSuccessStatusCode();
        var envelope = await response.Content.ReadFromJsonAsync<TelegramEnvelope<T>>(cancellationToken);
        if (envelope is not { Ok: true } || envelope.Result is null)
        {
            throw new HttpRequestException($"Telegram API rejected method '{method}'.");
        }

        return envelope.Result;
    }

    private sealed record TelegramEnvelope<T>(bool Ok, T? Result);

    private sealed record TelegramFile([property: JsonPropertyName("file_path")] string? Path);
}

/// <summary>
/// Структурированные журналы адаптера Telegram через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class SupportTelegramLog
{
    [LoggerMessage(EventId = 7321, Level = LogLevel.Warning, Message = "Rejected unsafe Telegram file path '{FilePath}'")]
    internal static partial void UnsafeFilePathRejected(ILogger logger, string filePath);
}
