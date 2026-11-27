using ProductsFlow.Support.Application.Intakes;
using Amazon.S3;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Support.Infrastructure.Messaging;
using ProductsFlow.Support.Infrastructure.Persistence;

namespace ProductsFlow.Support.Infrastructure.Audio;

internal sealed class TranscribeSupportVoice
{
    private readonly SupportDbContext database;
    private readonly SupportAudioStore audio;
    private readonly WhisperClient whisper;
    private readonly SupportTicketQueue queue;
    private readonly TimeProvider clock;

    public TranscribeSupportVoice(SupportDbContext database, SupportAudioStore audio, WhisperClient whisper,
        SupportTicketQueue queue, TimeProvider clock)
    {
        this.database = database;
        this.audio = audio;
        this.whisper = whisper;
        this.queue = queue;
        this.clock = clock;
    }

    public Task<List<Guid>> ReadDueAsync(CancellationToken cancellationToken)
    {
        var now = this.clock.GetUtcNow();
        return this.database.Intakes.AsNoTracking()
            .Where(row => row.Status == IntakeStatus.WaitingForTranscription && row.AvailableAt <= now)
            .OrderBy(row => row.AvailableAt).ThenBy(row => row.Id)
            .Select(row => row.Id).Take(8).ToListAsync(cancellationToken);
    }

    public async Task RunAsync(Guid intakeId, CancellationToken cancellationToken)
    {
        var now = this.clock.GetUtcNow();
        var lease = Guid.NewGuid();
        var claimed = await this.database.Intakes
            .Where(row => row.Id == intakeId && row.Status == IntakeStatus.WaitingForTranscription &&
                          row.AvailableAt <= now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.LeaseId, lease)
                .SetProperty(row => row.AvailableAt, now.AddMinutes(4)), cancellationToken);

        if (claimed == 0)
        {
            return;
        }

        var intake = await this.database.Intakes.SingleOrDefaultAsync(
            row => row.Id == intakeId && row.LeaseId == lease, cancellationToken);
        if (intake is null)
        {
            return;
        }

        try
        {
            using var source = await this.audio.GetAsync(intake.AudioKey!, cancellationToken);
            var text = await this.whisper.TranscribeAsync(source.ResponseStream, cancellationToken);
            if (text is { Length: > 0 and <= 10000 })
            {
                intake.Text = text;
                intake.Status = IntakeStatus.Ready;
                await this.queue.CreateAsync(intake.Id, cancellationToken);
            }
            else
            {
                MarkFailed(intake, "invalid_audio");
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                                          exception is AmazonS3Exception or HttpRequestException or
                                              OperationCanceledException or IOException
                                              or System.Text.Json.JsonException)
        {
            intake.Attempts++;

            if (intake.Attempts >= 3)
            {
                MarkFailed(intake, "transcription_unavailable");
            }
            else
            {
                intake.AvailableAt = this.clock.GetUtcNow().AddSeconds(intake.Attempts == 1 ? 5 : 30);
            }
        }

        intake.LeaseId = null;
        await this.database.SaveChangesAsync(cancellationToken);
    }

    private void MarkFailed(SupportIntakeRow intake, string code)
    {
        intake.Status = IntakeStatus.Failed;
        intake.FailureCode = code;
        if (intake.TelegramChatId is { } chatId)
        {
            this.database.Notifications.Add(new SupportNotificationRow
            {
                IntakeId = intake.Id,
                AuthorId = intake.AuthorId,
                ChatId = chatId,
                AvailableAt = this.clock.GetUtcNow()
            });
        }
    }
}
