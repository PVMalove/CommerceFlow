using System.Net.WebSockets;
using System.Text.Json;
using ProductsFlow.Security.Identity.Abstractions;
using ProductsFlow.Support.Api.Authentication;
using ProductsFlow.Support.Application.Identity;
using ProductsFlow.Support.Application.Realtime;

namespace ProductsFlow.Support.Api.Http;

internal sealed class SupportRealtime
{
    internal static readonly TimeSpan ProfileRevalidationInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan MaxRevalidationJitter = TimeSpan.FromSeconds(10);

    private readonly ISupportBoardSignals signals;
    private readonly ISupportIdentity identity;
    private readonly IAccessTokenVerifier? tokenVerifier;
    private readonly TimeProvider clock;

    public SupportRealtime(
        ISupportBoardSignals signals,
        ISupportIdentity identity,
        IAccessTokenVerifier? tokenVerifier = null,
        TimeProvider? clock = null)
    {
        this.signals = signals;
        this.identity = identity;
        this.tokenVerifier = tokenVerifier;
        this.clock = clock ?? TimeProvider.System;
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

    internal async Task SendFramesAsync(WebSocket socket, ISupportBoardSubscription subscription, string? token,
        CancellationToken cancellationToken)
    {
        // Начальный handshake уже прошёл живую проверку профиля в SupportAccessFilter.
        // На каждом кадре проверяем JWT локально (без сети), а живой профиль в Identity — раз в 60–70 секунд.
        var nextProfileRevalidationAt = NextRevalidationDeadline();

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
            if (!await ValidateSessionForFrameAsync(token, nextProfileRevalidationAt, socket, send.Token))
            {
                return;
            }

            if (this.clock.GetUtcNow() >= nextProfileRevalidationAt)
            {
                nextProfileRevalidationAt = NextRevalidationDeadline();
            }

            await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { type = frame }).AsMemory(),
                WebSocketMessageType.Text, true, send.Token);
        }
    }

    private async Task<bool> ValidateSessionForFrameAsync(
        string? token,
        DateTimeOffset nextProfileRevalidationAt,
        WebSocket socket,
        CancellationToken cancellationToken)
    {
        // 1. Быстрая локальная проверка подписи, срока действия и аудитории JWT через кэшированный JWKS (0 HTTP-запросов).
        if (this.tokenVerifier is not null)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "session expired",
                    cancellationToken);
                return false;
            }

            var verified = await this.tokenVerifier.VerifyAsync(token, cancellationToken);
            if (verified.IsFailure)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "session expired",
                    cancellationToken);
                return false;
            }
        }

        // 2. Периодическая ревалидация статуса и роли оператора в Identity (не на каждый burst board.changed).
        if (this.clock.GetUtcNow() < nextProfileRevalidationAt)
        {
            return true;
        }

        try
        {
            if (await this.identity.ResolveAsync(token, cancellationToken) is not { IsOperator: true })
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "session expired",
                    cancellationToken);
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
        {
            await socket.CloseOutputAsync((WebSocketCloseStatus)1013, "identity unavailable", cancellationToken);
            return false;
        }
    }

    private DateTimeOffset NextRevalidationDeadline()
    {
        var jitterMs = Random.Shared.Next(0, (int)MaxRevalidationJitter.TotalMilliseconds + 1);
        return this.clock.GetUtcNow() + ProfileRevalidationInterval + TimeSpan.FromMilliseconds(jitterMs);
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
