using ProductsFlow.Support.Application.Intakes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Support.Infrastructure.Intakes;
using ProductsFlow.Support.Infrastructure.Audio;

namespace ProductsFlow.Support.Infrastructure.Telegram;

internal sealed class SupportTelegramPollingWorker : BackgroundService
{
    private readonly IServiceScopeFactory scopes;
    private readonly SupportTelegramClient telegram;
    private readonly ILogger<SupportTelegramPollingWorker> logger;

    public SupportTelegramPollingWorker(IServiceScopeFactory scopes, SupportTelegramClient telegram,
        ILogger<SupportTelegramPollingWorker> logger)
    {
        this.scopes = scopes;
        this.telegram = telegram;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!this.telegram.IsEnabled)
        {
            return;
        }

        long offset = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var updates = await this.telegram.ReadAsync(offset, stoppingToken);
                foreach (var update in updates.OrderBy(item => item.UpdateId))
                {
                    await HandleAsync(update, stoppingToken);
                    offset = update.UpdateId + 1;
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                this.logger.LogWarning("Будет повторено чтение Telegram ({FailureType}).", exception.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private async Task HandleAsync(TelegramUpdate update, CancellationToken cancellationToken)
    {
        if (update.Message is not { Chat.Type: "private" } message)
        {
            return;
        }

        await using var scope = this.scopes.CreateAsyncScope();
        var grants = scope.ServiceProvider.GetRequiredService<SupportTelegramGrants>();
        var chatId = message.Chat.Id;

        if (message.Text?.StartsWith("/link ", StringComparison.Ordinal) == true)
        {
            var linked = await grants.LinkAsync(chatId, message.Text[6..].Trim(), cancellationToken);
            await ReplyAsync(chatId,
                linked ? "Можно отправить сообщение в поддержку." : "Получите новый код в кабинете ProductsFlow.",
                cancellationToken);
            return;
        }

        var author = await grants.ReadAuthorAsync(chatId, cancellationToken);
        if (author is null)
        {
            await ReplyAsync(chatId, "В кабинете ProductsFlow получите код и отправьте /link КОД.", cancellationToken);
            return;
        }

        var sourceKey = $"telegram:{chatId}:{message.MessageId}";
        var intake = scope.ServiceProvider.GetRequiredService<SupportIntake>();
        if (message.Voice is { } voice)
        {
            if (voice.FileSize > SupportAudioUpload.MaxBytes || voice.Duration > 120)
            {
                await ReplyAsync(chatId, "Отправьте голосовое до 8 МБ и двух минут.", cancellationToken);
                return;
            }

            await using var audio = await this.telegram.DownloadAsync(voice.FileId, cancellationToken);
            if (audio is null || audio.Length == 0)
            {
                await ReplyAsync(chatId, "Голосовое сообщение не удалось прочитать.", cancellationToken);
                return;
            }

            await intake.AcceptAsync(author.Value, sourceKey, "Голосовое обращение", null, audio,
                cancellationToken, chatId);
        }
        else if (message.Text?.Trim() is { Length: > 0 and <= 10000 } text && !text.StartsWith('/'))
        {
            await intake.AcceptAsync(author.Value, sourceKey, "Обращение из Telegram", text, null,
                cancellationToken, chatId);
        }
        else
        {
            await ReplyAsync(chatId, "Отправьте текст или голосовое сообщение.", cancellationToken);
            return;
        }

        await ReplyAsync(chatId, "Сообщение принято в обработку.", cancellationToken);
    }

    private async Task ReplyAsync(long chatId, string text, CancellationToken cancellationToken)
    {
        try
        {
            await this.telegram.NotifyAsync(chatId, text, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                                          exception is HttpRequestException or OperationCanceledException)
        {
            this.logger.LogWarning("Не удалось подтвердить приём в Telegram.");
        }
    }
}
