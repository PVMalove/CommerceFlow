using System.Text.Json;
using Amazon.S3;
using Microsoft.Extensions.Logging;
using Npgsql;
using ProductsFlow.Support.Application.Intakes;
using ProductsFlow.Support.Persistence.Postgres;
using ProductsFlow.Support.Storage.Audio;

namespace ProductsFlow.Support.Host.VoiceWorker;

/// <summary>
/// Продакшн-процессор голосовых заявок Support поверх PostgreSQL, MinIO/S3 и Python Whisper:
/// атомарно захватывает аренду заявки (<c>LeaseId</c>), загружает аудио, расшифровывает через Whisper,
/// переводит заявку в <see cref="IntakeStatus.Ready"/> либо выполняет backoff / фиксацию отказа.
/// </summary>
/// <param name="connections">Фабрика подключений PostgreSQL Support.</param>
/// <param name="audioStorage">Клиент приватного S3/MinIO бакета аудиооригиналов.</param>
/// <param name="whisper">HTTP-клиент сервиса распознавания речи Python Whisper.</param>
/// <param name="clock">Источник времени UTC.</param>
/// <param name="logger">Структурированный журнал.</param>
public sealed class PostgresSupportVoiceJobProcessor(
    ISupportPostgresConnectionFactory connections,
    ISupportAudioStorage audioStorage,
    ISupportWhisperClient whisper,
    TimeProvider clock,
    ILogger<PostgresSupportVoiceJobProcessor> logger) : ISupportVoiceJobProcessor
{
    private const int FallbackBatchSize = 8;

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> ReadDueAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await connections.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT "Id"
            FROM support.intakes
            WHERE "Status" = @waiting AND "AvailableAt" <= @now
            ORDER BY "AvailableAt", "Id"
            LIMIT @limit
            """,
            connection);
        command.Parameters.AddWithValue("waiting", (int)IntakeStatus.WaitingForTranscription);
        command.Parameters.AddWithValue("now", clock.GetUtcNow());
        command.Parameters.AddWithValue("limit", FallbackBatchSize);

        var due = new List<Guid>(FallbackBatchSize);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            due.Add(reader.GetGuid(0));
        }

        return due;
    }

    /// <inheritdoc />
    public async Task ProcessAsync(Guid intakeId, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var lease = Guid.NewGuid();
        ClaimedIntake? claimed;

        await using (var claimConnection = await connections.OpenConnectionAsync(cancellationToken))
        await using (var claimCommand = new NpgsqlCommand(
            """
            UPDATE support.intakes
            SET "LeaseId" = @lease, "AvailableAt" = @leaseUntil
            WHERE "Id" = @id AND "Status" = @waiting AND "AvailableAt" <= @now
            RETURNING "AudioKey", "AuthorId", "TelegramChatId", "Attempts"
            """,
            claimConnection))
        {
            claimCommand.Parameters.AddWithValue("lease", lease);
            claimCommand.Parameters.AddWithValue("leaseUntil", now.AddMinutes(4));
            claimCommand.Parameters.AddWithValue("id", intakeId);
            claimCommand.Parameters.AddWithValue("waiting", (int)IntakeStatus.WaitingForTranscription);
            claimCommand.Parameters.AddWithValue("now", now);

            await using var reader = await claimCommand.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return;
            }

            claimed = new ClaimedIntake(
                reader.IsDBNull(0) ? null : reader.GetString(0),
                reader.GetGuid(1),
                reader.IsDBNull(2) ? null : reader.GetInt64(2),
                reader.GetInt32(3));
        }

        var nextStatus = IntakeStatus.WaitingForTranscription;
        string? text = null;
        string? failureCode = null;
        var attempts = claimed.Attempts;
        var nextAvailableAt = now;

        try
        {
            if (string.IsNullOrWhiteSpace(claimed.AudioKey))
            {
                nextStatus = IntakeStatus.Failed;
                failureCode = "invalid_audio";
            }
            else
            {
                using var source = await audioStorage.GetAsync(claimed.AudioKey, cancellationToken);
                var transcript = await whisper.TranscribeAsync(source.ResponseStream, cancellationToken);
                if (transcript is { Length: > 0 and <= 10_000 })
                {
                    text = transcript;
                    nextStatus = IntakeStatus.Ready;
                }
                else
                {
                    nextStatus = IntakeStatus.Failed;
                    failureCode = "invalid_audio";
                }
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                                          exception is AmazonS3Exception or HttpRequestException or
                                              OperationCanceledException or IOException or JsonException)
        {
            attempts++;
            SupportVoiceWorkerLog.TranscriptionTransientFailure(logger, exception, intakeId, attempts);
            if (attempts >= 3)
            {
                nextStatus = IntakeStatus.Failed;
                failureCode = "transcription_unavailable";
            }
            else
            {
                nextStatus = IntakeStatus.WaitingForTranscription;
                nextAvailableAt = clock.GetUtcNow().AddSeconds(attempts == 1 ? 5 : 30);
            }
        }

        await using var finalizeConnection = await connections.OpenConnectionAsync(cancellationToken);
        await using var transaction = await finalizeConnection.BeginTransactionAsync(cancellationToken);
        await using (var update = new NpgsqlCommand(
            """
            UPDATE support.intakes
            SET "Status" = @status,
                "Text" = @text,
                "FailureCode" = @failureCode,
                "Attempts" = @attempts,
                "AvailableAt" = @availableAt,
                "LeaseId" = NULL
            WHERE "Id" = @id AND "LeaseId" = @lease
            """,
            finalizeConnection,
            transaction))
        {
            update.Parameters.AddWithValue("status", (int)nextStatus);
            update.Parameters.AddWithValue("text", (object?)text ?? DBNull.Value);
            update.Parameters.AddWithValue("failureCode", (object?)failureCode ?? DBNull.Value);
            update.Parameters.AddWithValue("attempts", attempts);
            update.Parameters.AddWithValue("availableAt", nextAvailableAt);
            update.Parameters.AddWithValue("id", intakeId);
            update.Parameters.AddWithValue("lease", lease);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        if (nextStatus == IntakeStatus.Failed && claimed.TelegramChatId is { } chatId)
        {
            await using var notify = new NpgsqlCommand(
                """
                INSERT INTO support.telegram_notifications ("IntakeId", "AuthorId", "ChatId", "TicketId", "Attempts", "AvailableAt")
                VALUES (@intakeId, @authorId, @chatId, NULL, 0, @availableAt)
                ON CONFLICT ("IntakeId") DO NOTHING
                """,
                finalizeConnection,
                transaction);
            notify.Parameters.AddWithValue("intakeId", intakeId);
            notify.Parameters.AddWithValue("authorId", claimed.AuthorId);
            notify.Parameters.AddWithValue("chatId", chatId);
            notify.Parameters.AddWithValue("availableAt", clock.GetUtcNow());
            await notify.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private sealed record ClaimedIntake(string? AudioKey, Guid AuthorId, long? TelegramChatId, int Attempts);
}
