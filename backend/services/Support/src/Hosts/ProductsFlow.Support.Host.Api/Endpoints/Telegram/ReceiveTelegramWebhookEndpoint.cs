using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProductsFlow.Observability.Hardening;
using ProductsFlow.Support.Persistence.Postgres;

namespace ProductsFlow.Support.Host.Api.Endpoints.Telegram;

/// <summary>
/// REPR-эндпоинт приёма входящих обновлений Telegram Webhook (<c>POST /api/v1/support/telegram/webhook</c>).
/// Проверяет секретный токен <c>X-Telegram-Bot-Api-Secret-Token</c> за константное время, валидирует <c>update_id</c>
/// и идемпотентно ставит обновление в долговечную очередь PostgreSQL для горизонтально масштабируемого <c>Host.TelegramWorker</c>.
/// </summary>
public sealed class ReceiveTelegramWebhookEndpoint : IEndpoint
{
    private const string SecretHeaderName = "X-Telegram-Bot-Api-Secret-Token";
    private const int MaxPayloadBytes = 64 * 1024;
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 16 };

    /// <inheritdoc />
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/support/telegram/webhook", async (
            HttpContext context,
            IConfiguration configuration,
            ISupportTelegramWebhookStore webhookStore,
            CancellationToken cancellationToken) =>
        {
            var expectedSecret = configuration["Support:TelegramWebhookSecret"];
            if (string.IsNullOrWhiteSpace(expectedSecret))
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            if (!context.Request.Headers.TryGetValue(SecretHeaderName, out var providedValues)
                || providedValues.Count != 1
                || !ConstantTimeEquals(expectedSecret, providedValues[0] ?? string.Empty))
            {
                return Results.Unauthorized();
            }

            if (context.Request.ContentLength is > MaxPayloadBytes)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            int read;
            while ((read = await context.Request.Body.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > MaxPayloadBytes)
                {
                    return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                }

                buffer.Write(chunk, 0, read);
            }

            if (buffer.Length == 0)
            {
                return Results.BadRequest(new { code = "invalid_webhook_payload" });
            }

            var rawBytes = buffer.ToArray();
            long updateId;
            try
            {
                using var document = JsonDocument.Parse(rawBytes, JsonOptions);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("update_id", out var idElement)
                    || idElement.ValueKind != JsonValueKind.Number
                    || !idElement.TryGetInt64(out updateId)
                    || updateId <= 0)
                {
                    return Results.BadRequest(new { code = "invalid_webhook_payload" });
                }
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { code = "invalid_webhook_payload" });
            }

            var rawJson = Encoding.UTF8.GetString(rawBytes);
            await webhookStore.EnqueueAsync(updateId, rawJson, cancellationToken);
            return Results.Ok(new { status = "accepted", update_id = updateId });
        })
        .RequireRateLimiting(ProductsFlowRateLimitPolicies.Webhook);
    }

    private static bool ConstantTimeEquals(string expected, string actual)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var actualBytes = Encoding.UTF8.GetBytes(actual);
        return expectedBytes.Length == actualBytes.Length
               && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }
}
