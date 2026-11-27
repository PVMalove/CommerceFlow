using System.Net.Http.Json;
using ProductsFlow.Support.Application.Intakes;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProductsFlow.Support.Infrastructure.Audio;

namespace ProductsFlow.Support.Infrastructure.Telegram;

internal sealed class SupportTelegramClient
{
    private readonly HttpClient client;
    private readonly string token;

    public SupportTelegramClient(HttpClient client, IConfiguration settings)
    {
        this.client = client;
        this.token = settings["Telegram:Token"] ?? string.Empty;
    }

    public bool IsEnabled => this.token.Length > 0;

    public Task<TelegramUpdate[]> ReadAsync(long offset, CancellationToken cancellationToken)
    {
        return SendAsync<TelegramUpdate[]>("getUpdates",
            new { timeout = 20, offset, allowed_updates = new[] { "message" } }, cancellationToken);
    }

    public Task NotifyAsync(long chatId, string text, CancellationToken cancellationToken)
    {
        return SendAsync<JsonElement>("sendMessage", new { chat_id = chatId, text }, cancellationToken);
    }

    public async Task<MemoryStream?> DownloadAsync(string fileId, CancellationToken cancellationToken)
    {
        using var download = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        download.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var file = await SendAsync<TelegramFile>("getFile", new { file_id = fileId }, download.Token);
            if (string.IsNullOrEmpty(file.Path) || file.Path.Split('/').Any(segment =>
                    segment is "." or ".." or "" || !segment.All(character =>
                        char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')))
            {
                return null;
            }

            using var response = await this.client.GetAsync($"file/bot{this.token}/{file.Path}",
                HttpCompletionOption.ResponseHeadersRead, download.Token);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(download.Token);
            return await SupportAudioUpload.ReadAsync(stream, download.Token);
        }
        catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.BadRequest
                                                         or HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private async Task<T> SendAsync<T>(string method, object payload, CancellationToken cancellationToken)
    {
        using var response = await this.client.PostAsJsonAsync($"bot{this.token}/{method}", payload, cancellationToken);
        response.EnsureSuccessStatusCode();
        var envelope = await response.Content.ReadFromJsonAsync<TelegramResult<T>>(cancellationToken);
        if (envelope is not { Ok: true } || envelope.Result is null)
        {
            throw new HttpRequestException("Telegram did not accept the request.");
        }

        return envelope.Result;
    }

    private sealed record TelegramResult<T>(bool Ok, T? Result);

    private sealed record TelegramFile(
        [property: JsonPropertyName("file_path")]
        string? Path);
}
