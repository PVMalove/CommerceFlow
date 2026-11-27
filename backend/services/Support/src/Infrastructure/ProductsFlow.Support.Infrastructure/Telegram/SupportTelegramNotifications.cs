using Microsoft.EntityFrameworkCore;
using ProductsFlow.Support.Infrastructure.Persistence;

namespace ProductsFlow.Support.Infrastructure.Telegram;

internal sealed class SupportTelegramNotifications
{
    private readonly SupportDbContext database;
    private readonly SupportTelegramClient telegram;
    private readonly SupportTelegramGrants grants;
    private readonly TimeProvider clock;

    public SupportTelegramNotifications(SupportDbContext database, SupportTelegramClient telegram,
        SupportTelegramGrants grants, TimeProvider clock)
    {
        this.database = database;
        this.telegram = telegram;
        this.grants = grants;
        this.clock = clock;
    }

    public async Task DispatchAsync(CancellationToken cancellationToken)
    {
        var now = this.clock.GetUtcNow();
        var due = this.database.Notifications.Where(row =>
            row.SentAt == null && row.Attempts < 3 && row.AvailableAt <= now);
        var ids = await due.OrderBy(row => row.AvailableAt).Select(row => row.IntakeId)
            .Take(8).ToListAsync(cancellationToken);

        foreach (var id in ids)
        {
            var lease = Guid.NewGuid();
            if (await due.Where(row => row.IntakeId == id).ExecuteUpdateAsync(setters =>
                    setters.SetProperty(row => row.LeaseId, lease)
                        .SetProperty(row => row.AvailableAt, now.AddMinutes(2)), cancellationToken) == 0)
            {
                continue;
            }

            var notification = await this.database.Notifications.SingleOrDefaultAsync(
                row => row.IntakeId == id && row.LeaseId == lease, cancellationToken);
            if (notification is null)
            {
                continue;
            }

            try
            {
                var author = await this.grants.ReadAuthorAsync(notification.ChatId, cancellationToken);
                if (author == notification.AuthorId)
                {
                    var text = notification.TicketId is { } ticketId
                        ? $"Создано обращение {ticketId}."
                        : "Обращение не удалось создать. Попробуйте отправить его ещё раз.";
                    await this.telegram.NotifyAsync(notification.ChatId, text, cancellationToken);
                }

                notification.SentAt = this.clock.GetUtcNow();
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                                              exception is HttpRequestException or OperationCanceledException)
            {
                notification.Attempts++;
                notification.AvailableAt = this.clock.GetUtcNow().AddSeconds(notification.Attempts == 1 ? 5 : 30);
            }

            notification.LeaseId = null;
            await this.database.SaveChangesAsync(cancellationToken);
        }
    }
}
