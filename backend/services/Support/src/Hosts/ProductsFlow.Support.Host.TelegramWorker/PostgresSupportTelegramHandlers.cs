using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Npgsql;
using ProductsFlow.Support.Application.Intakes;
using ProductsFlow.Support.Persistence.Postgres;
using ProductsFlow.Support.Telegram;

namespace ProductsFlow.Support.Host.TelegramWorker;

/// <summary>
/// Продакшн-обработчик входящих обновлений Telegram Bot API поверх PostgreSQL:
/// привязка чата по одноразовому коду <c>/link</c> (SHA-256) и идемпотентный приём текстовых обращений
/// в таблицу <c>support.intakes</c> (<see cref="IntakeStatus.Ready"/>).
/// </summary>
/// <param name="connections">Фабрика подключений PostgreSQL Support.</param>
/// <param name="botClient">HTTP-клиент Telegram Bot API.</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="logger">Структурированный журнал.</param>
public sealed class PostgresSupportTelegramUpdateHandler(
    ISupportPostgresConnectionFactory connections,
    ISupportTelegramBotClient botClient,
    TimeProvider clock,
    ILogger<PostgresSupportTelegramUpdateHandler> logger) : ISupportTelegramUpdateHandler
{
    /// <inheritdoc />
    public async Task HandleUpdateAsync(TelegramBotUpdate update, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (update.Message is not { Chat.Type: "private" } message)
        {
            return;
        }

        var chatId = message.Chat.Id;
        if (message.Text?.StartsWith("/link ", StringComparison.Ordinal) == true)
        {
            var code = message.Text[6..].Trim();
            var linked = await LinkChatAsync(chatId, code, cancellationToken);
            await ReplySafeAsync(
                chatId,
                linked ? "Можно отправить сообщение в поддержку." : "Получите новый код в кабинете ProductsFlow.",
                cancellationToken);
            return;
        }

        var authorId = await ReadActiveAuthorAsync(chatId, cancellationToken);
        if (authorId is null)
        {
            await ReplySafeAsync(
                chatId,
                "В кабинете ProductsFlow получите код и отправьте /link КОД.",
                cancellationToken);
            return;
        }

        if (message.Voice is not null)
        {
            await ReplySafeAsync(
                chatId,
                "Отправьте текстовое сообщение либо запишите голосовое обращение в веб-кабинете ProductsFlow.",
                cancellationToken);
            return;
        }

        if (message.Text?.Trim() is not { Length: > 0 and <= 10_000 } text || text.StartsWith('/'))
        {
            await ReplySafeAsync(chatId, "Отправьте текстовое сообщение в поддержку.", cancellationToken);
            return;
        }

        var accepted = await AcceptTextIntakeAsync(
            authorId.Value,
            $"telegram:{chatId}:{message.MessageId}",
            text,
            chatId,
            cancellationToken);

        await ReplySafeAsync(
            chatId,
            accepted ? "Сообщение принято в обработку." : "Не удалось принять сообщение.",
            cancellationToken);
    }

    private async Task<bool> LinkChatAsync(long chatId, string code, CancellationToken cancellationToken)
    {
        if (code.Length != 32)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));

        await using var connection = await connections.OpenConnectionAsync(cancellationToken);
        await using (var existing = new NpgsqlCommand(
            """
            SELECT "CodeHash"
            FROM support.telegram_grants
            WHERE "ChatId" = @chatId AND "ExpiresAt" > @now
            LIMIT 1
            """,
            connection))
        {
            existing.Parameters.AddWithValue("chatId", chatId);
            existing.Parameters.AddWithValue("now", now);
            if (await existing.ExecuteScalarAsync(cancellationToken) is string currentHash)
            {
                return string.Equals(currentHash, hash, StringComparison.Ordinal);
            }
        }

        await using (var cleanup = new NpgsqlCommand(
            """
            DELETE FROM support.telegram_grants
            WHERE "ChatId" = @chatId AND "ExpiresAt" <= @now
            """,
            connection))
        {
            cleanup.Parameters.AddWithValue("chatId", chatId);
            cleanup.Parameters.AddWithValue("now", now);
            await cleanup.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var bind = new NpgsqlCommand(
            """
            UPDATE support.telegram_grants
            SET "ChatId" = @chatId
            WHERE "CodeHash" = @hash AND "ExpiresAt" > @now AND "ChatId" IS NULL
            """,
            connection);
        bind.Parameters.AddWithValue("chatId", chatId);
        bind.Parameters.AddWithValue("hash", hash);
        bind.Parameters.AddWithValue("now", now);
        return await bind.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private async Task<Guid?> ReadActiveAuthorAsync(long chatId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT "AuthorId"
            FROM support.telegram_grants
            WHERE "ChatId" = @chatId AND "ExpiresAt" > @now
            LIMIT 1
            """,
            connection);
        command.Parameters.AddWithValue("chatId", chatId);
        command.Parameters.AddWithValue("now", clock.GetUtcNow());
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is Guid authorId ? authorId : null;
    }

    private async Task<bool> AcceptTextIntakeAsync(
        Guid authorId,
        string sourceKey,
        string text,
        long chatId,
        CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var deletedCheck = new NpgsqlCommand(
            """
            SELECT 1 FROM support.deleted_users WHERE "Id" = @authorId LIMIT 1
            """,
            connection,
            transaction))
        {
            deletedCheck.Parameters.AddWithValue("authorId", authorId);
            if (await deletedCheck.ExecuteScalarAsync(cancellationToken) is not null)
            {
                return false;
            }
        }

        var now = clock.GetUtcNow();
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO support.intakes ("Id", "AuthorId", "SourceKey", "Subject", "Text", "TelegramChatId", "Status", "Attempts", "AvailableAt", "CreatedAt")
            VALUES (@id, @authorId, @sourceKey, @subject, @text, @chatId, @status, 0, @now, @now)
            ON CONFLICT ("AuthorId", "SourceKey") DO NOTHING
            """,
            connection,
            transaction))
        {
            insert.Parameters.AddWithValue("id", Guid.NewGuid());
            insert.Parameters.AddWithValue("authorId", authorId);
            insert.Parameters.AddWithValue("sourceKey", sourceKey);
            insert.Parameters.AddWithValue("subject", "Обращение из Telegram");
            insert.Parameters.AddWithValue("text", text);
            insert.Parameters.AddWithValue("chatId", chatId);
            insert.Parameters.AddWithValue("status", (int)IntakeStatus.Ready);
            insert.Parameters.AddWithValue("now", now);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private async Task ReplySafeAsync(long chatId, string text, CancellationToken cancellationToken)
    {
        try
        {
            await botClient.SendMessageAsync(chatId, text, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                                          exception is HttpRequestException or OperationCanceledException)
        {
            SupportTelegramWorkerLog.ReplyDeliveryFailed(logger, exception, chatId);
        }
    }
}

/// <summary>
/// Продакшн-диспетчер исходящих Telegram-уведомлений Support из <c>support.telegram_notifications</c>
/// с атомарной арендой строк (<c>LeaseId</c>) и backoff при сетевых сбоях.
/// </summary>
/// <param name="connections">Фабрика подключений PostgreSQL Support.</param>
/// <param name="botClient">HTTP-клиент Telegram Bot API.</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="logger">Структурированный журнал.</param>
public sealed class PostgresSupportTelegramNotificationDispatcher(
    ISupportPostgresConnectionFactory connections,
    ISupportTelegramBotClient botClient,
    TimeProvider clock,
    ILogger<PostgresSupportTelegramNotificationDispatcher> logger) : ISupportTelegramNotificationDispatcher
{
    private const int BatchSize = 8;

    /// <inheritdoc />
    public async Task<int> DispatchPendingAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var ids = new List<Guid>(BatchSize);

        await using (var scanConnection = await connections.OpenConnectionAsync(cancellationToken))
        await using (var scanCommand = new NpgsqlCommand(
            """
            SELECT "IntakeId"
            FROM support.telegram_notifications
            WHERE "SentAt" IS NULL AND "Attempts" < 3 AND "AvailableAt" <= @now
            ORDER BY "AvailableAt"
            LIMIT @limit
            """,
            scanConnection))
        {
            scanCommand.Parameters.AddWithValue("now", now);
            scanCommand.Parameters.AddWithValue("limit", BatchSize);
            await using var reader = await scanCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                ids.Add(reader.GetGuid(0));
            }
        }

        var sentCount = 0;
        foreach (var intakeId in ids)
        {
            var lease = Guid.NewGuid();
            ClaimedNotification? claimed;

            await using (var claimConnection = await connections.OpenConnectionAsync(cancellationToken))
            await using (var claimCommand = new NpgsqlCommand(
                """
                UPDATE support.telegram_notifications
                SET "LeaseId" = @lease, "AvailableAt" = @leaseUntil
                WHERE "IntakeId" = @intakeId AND "SentAt" IS NULL AND "Attempts" < 3 AND "AvailableAt" <= @now
                RETURNING "AuthorId", "ChatId", "TicketId", "Attempts"
                """,
                claimConnection))
            {
                claimCommand.Parameters.AddWithValue("lease", lease);
                claimCommand.Parameters.AddWithValue("leaseUntil", now.AddMinutes(2));
                claimCommand.Parameters.AddWithValue("intakeId", intakeId);
                claimCommand.Parameters.AddWithValue("now", now);

                await using var reader = await claimCommand.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    continue;
                }

                claimed = new ClaimedNotification(
                    reader.GetGuid(0),
                    reader.GetInt64(1),
                    reader.IsDBNull(2) ? null : reader.GetGuid(2),
                    reader.GetInt32(3));
            }

            DateTimeOffset? sentAt = null;
            var attempts = claimed.Attempts;
            var nextAvailableAt = now;

            try
            {
                var activeAuthor = await ReadActiveAuthorAsync(claimed.ChatId, cancellationToken);
                if (activeAuthor == claimed.AuthorId)
                {
                    var text = claimed.TicketId is { } ticketId
                        ? $"Создано обращение {ticketId}."
                        : "Обращение не удалось создать. Попробуйте отправить его ещё раз.";
                    await botClient.SendMessageAsync(claimed.ChatId, text, cancellationToken);
                    sentCount++;
                }

                sentAt = clock.GetUtcNow();
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                                              exception is HttpRequestException or OperationCanceledException)
            {
                attempts++;
                nextAvailableAt = clock.GetUtcNow().AddSeconds(attempts == 1 ? 5 : 30);
                SupportTelegramWorkerLog.NotificationTransientFailure(logger, exception, intakeId, attempts);
            }

            await using var finalizeConnection = await connections.OpenConnectionAsync(cancellationToken);
            await using var update = new NpgsqlCommand(
                """
                UPDATE support.telegram_notifications
                SET "SentAt" = @sentAt,
                    "Attempts" = @attempts,
                    "AvailableAt" = @availableAt,
                    "LeaseId" = NULL
                WHERE "IntakeId" = @intakeId AND "LeaseId" = @lease
                """,
                finalizeConnection);
            update.Parameters.AddWithValue("sentAt", (object?)sentAt ?? DBNull.Value);
            update.Parameters.AddWithValue("attempts", attempts);
            update.Parameters.AddWithValue("availableAt", nextAvailableAt);
            update.Parameters.AddWithValue("intakeId", intakeId);
            update.Parameters.AddWithValue("lease", lease);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        return sentCount;
    }

    private async Task<Guid?> ReadActiveAuthorAsync(long chatId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT "AuthorId"
            FROM support.telegram_grants
            WHERE "ChatId" = @chatId AND "ExpiresAt" > @now
            LIMIT 1
            """,
            connection);
        command.Parameters.AddWithValue("chatId", chatId);
        command.Parameters.AddWithValue("now", clock.GetUtcNow());
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is Guid authorId ? authorId : null;
    }

    private sealed record ClaimedNotification(Guid AuthorId, long ChatId, Guid? TicketId, int Attempts);
}
