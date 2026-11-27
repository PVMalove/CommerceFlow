using System.Net.Http.Json;
using System.Net;

namespace ProductsFlow.Support.Infrastructure.Audio;

internal sealed class WhisperClient
{
    private readonly HttpClient client;

    public WhisperClient(HttpClient client)
    {
        this.client = client;
    }

    public async Task<string?> TranscribeAsync(Stream audio, CancellationToken cancellationToken)
    {
        using var content = new StreamContent(audio);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var response = await this.client.PostAsync("/transcribe", content, cancellationToken);
        if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Transcript>(cancellationToken))?.Text?.Trim();
    }

    private sealed record Transcript(string? Text);
}
