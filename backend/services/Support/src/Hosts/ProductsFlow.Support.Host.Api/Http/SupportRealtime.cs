using ProductsFlow.Support.Application.Identity;
using System.Net.WebSockets;
using System.Text.Json;
using ProductsFlow.Support.Api.Authentication;
using ProductsFlow.Support.Application.Realtime;

namespace ProductsFlow.Support.Api.Http;

internal sealed class SupportRealtime
{
    private readonly ISupportBoardSignals signals;
    private readonly ISupportIdentity identity;

    public SupportRealtime(ISupportBoardSignals signals, ISupportIdentity identity)
    {
        this.signals = signals;
        this.identity = identity;
    }

    public async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest || !SupportAccessFilter.IsSameOrigin(context) ||
            !SupportAccessFilter.Current(context).IsOperator)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await using var subscription = await this.signals.SubscribeAsync();
        if (subscription is null)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var receiver = WaitForCloseAsync(socket, connection);

        try
        {
            await SendFramesAsync(socket, subscription, SupportCredentials.ReadToken(context.Request),
                connection.Token);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
            // Соединение закрыто клиентом либо прервано по таймауту.
        }
        finally
        {
            await connection.CancelAsync();
            await receiver;
        }
    }

    private async Task SendFramesAsync(WebSocket socket, ISupportBoardSubscription subscription, string? token,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            heartbeat.CancelAfter(TimeSpan.FromSeconds(25));
            var frame = "ping";
            try
            {
                await subscription.ReadAsync(heartbeat.Token);
                frame = "board.changed";
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Истёк интервал heartbeat, проверяем сессию перед отправкой кадра.
            }

            using var send = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            send.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                if (await this.identity.ResolveAsync(token, send.Token) is not { IsOperator: true })
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "session expired", send.Token);
                    return;
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
            {
                await socket.CloseOutputAsync((WebSocketCloseStatus)1013, "identity unavailable", send.Token);
                return;
            }

            await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { type = frame }).AsMemory(),
                WebSocketMessageType.Text, true, send.Token);
        }
    }

    private static async Task WaitForCloseAsync(WebSocket socket, CancellationTokenSource connection)
    {
        try
        {
            var buffer = new byte[256];
            while (!connection.IsCancellationRequested)
            {
                var message = await socket.ReceiveAsync(buffer.AsMemory(), connection.Token);
                if (message.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }
            }
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
            // У клиента пропало соединение.
        }

        await connection.CancelAsync();
    }
}
