using System.Data;
using ProductsFlow.Support.Application.Intakes;
using Microsoft.Extensions.Logging;
using Amazon.S3;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProductsFlow.Support.Infrastructure.Audio;
using ProductsFlow.Support.Infrastructure.Messaging;
using ProductsFlow.Support.Infrastructure.Persistence;
using StackExchange.Redis;

namespace ProductsFlow.Support.Infrastructure.Intakes;

internal sealed class SupportIntake : ISupportIntake
{
    private readonly SupportDbContext database;
    private readonly SupportAudioStore audioStore;
    private readonly SupportTicketQueue queue;
    private readonly SupportRedis redis;
    private readonly TimeProvider clock;
    private readonly ILogger<SupportIntake> logger;

    public SupportIntake(SupportDbContext database, SupportAudioStore audioStore, SupportTicketQueue queue,
        SupportRedis redis, TimeProvider clock, ILogger<SupportIntake> logger)
    {
        this.database = database;
        this.audioStore = audioStore;
        this.queue = queue;
        this.redis = redis;
        this.clock = clock;
        this.logger = logger;
    }

    public async Task<SupportIntakeView?> AcceptAsync(Guid authorId, string sourceKey, string subject, string? text,
        Stream? audio, CancellationToken cancellationToken, long? telegramChatId = null)
    {
        if (await this.database.DeletedUsers.AnyAsync(row => row.Id == authorId, cancellationToken))
        {
            return null;
        }

        var existing = await FindAsync(authorId, sourceKey, cancellationToken);
        if (existing is not null)
        {
            return View(existing);
        }

        var id = Guid.NewGuid();
        var audioKey = audio is null ? null : $"intakes/{id:N}";
        if (audioKey is not null)
        {
            await this.audioStore.PutAsync(audioKey, audio!, cancellationToken);
        }

        await using var transaction = await this.database.Database.BeginTransactionAsync(IsolationLevel.Serializable,
            cancellationToken);
        if (await this.database.DeletedUsers.AnyAsync(row => row.Id == authorId, cancellationToken))
        {
            if (audioKey is not null)
            {
                await this.audioStore.DeleteAsync(audioKey, cancellationToken);
            }

            return null;
        }

        var now = this.clock.GetUtcNow();
        var intake = new SupportIntakeRow
        {
            Id = id,
            AuthorId = authorId,
            SourceKey = sourceKey,
            Subject = subject,
            Text = text,
            AudioKey = audioKey,
            TelegramChatId = telegramChatId,
            CreatedAt = now,
            AvailableAt = now,
            Status = audioKey is null ? IntakeStatus.Ready : IntakeStatus.WaitingForTranscription
        };

        this.database.Intakes.Add(intake);
        if (audioKey is null)
        {
            await this.queue.CreateAsync(id, cancellationToken);
        }

        try
        {
            await this.database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is PostgresException
                                          {
                                              SqlState: PostgresErrorCodes.SerializationFailure
                                          } or DbUpdateException
                                          {
                                              InnerException: PostgresException
                                              {
                                                  SqlState: PostgresErrorCodes.SerializationFailure
                                              } or PostgresException
                                              {
                                                  SqlState: PostgresErrorCodes.UniqueViolation,
                                                  ConstraintName: "IX_intakes_AuthorId_SourceKey"
                                              }
                                          })
        {
            await transaction.RollbackAsync(cancellationToken);
            this.database.ChangeTracker.Clear();
            if (audioKey is not null)
            {
                try
                {
                    await this.audioStore.DeleteAsync(audioKey, cancellationToken);
                }
                catch (Exception cleanup) when (cleanup is AmazonS3Exception or HttpRequestException)
                {
                    this.logger.LogWarning("Не удалось удалить лишний объект аудио после повторного запроса.");
                }
            }

            var duplicate = await FindAsync(authorId, sourceKey, cancellationToken);
            if (duplicate is not null)
            {
                return View(duplicate);
            }

            if (await this.database.DeletedUsers.AnyAsync(row => row.Id == authorId, cancellationToken))
            {
                return null;
            }

            throw;
        }

        if (audioKey is not null)
        {
            try
            {
                await this.redis.SignalVoiceAsync(id);
            }
            catch (RedisException)
            {
                this.logger.LogWarning("Задание транскрипции {IntakeId} ожидает фонового чтения PostgreSQL.", id);
            }
        }

        return View(intake);
    }

    public async Task<SupportIntakeView?> ReadAsync(Guid id, Guid authorId, CancellationToken cancellationToken)
    {
        var row = await this.database.Intakes.AsNoTracking().SingleOrDefaultAsync(
            intake => intake.Id == id && intake.AuthorId == authorId, cancellationToken);
        return row is null ? null : View(row);
    }

    private static SupportIntakeView View(SupportIntakeRow row)
    {
        return new SupportIntakeView(row.Id, row.Status, row.TicketId, row.FailureCode);
    }

    private Task<SupportIntakeRow?> FindAsync(Guid authorId, string sourceKey, CancellationToken cancellationToken)
    {
        return this.database.Intakes.AsNoTracking().SingleOrDefaultAsync(
            row => row.AuthorId == authorId && row.SourceKey == sourceKey, cancellationToken);
    }
}
