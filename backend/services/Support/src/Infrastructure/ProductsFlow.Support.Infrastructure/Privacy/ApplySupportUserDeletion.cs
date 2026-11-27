using System.Data;
using System.Diagnostics;
using System.Text.Json;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Support.Infrastructure.Messaging;
using ProductsFlow.Support.Infrastructure.Persistence;

namespace ProductsFlow.Support.Infrastructure.Privacy;

internal sealed class ApplySupportUserDeletion
{
    private readonly SupportDbContext database;
    private readonly SupportTicketQueue queue;
    private readonly ITransactionalEventOutbox outbox;
    private readonly ISendEndpointProvider endpoints;
    private readonly TimeProvider clock;

    public ApplySupportUserDeletion(SupportDbContext database, SupportTicketQueue queue,
        ITransactionalEventOutbox outbox, ISendEndpointProvider endpoints, TimeProvider? clock = null)
    {
        this.database = database;
        this.queue = queue;
        this.outbox = outbox;
        this.endpoints = endpoints;
        this.clock = clock ?? TimeProvider.System;
    }

    public async Task HandleAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var transaction = await this.database.Database.BeginTransactionAsync(IsolationLevel.Serializable,
            cancellationToken);
        if (await this.database.DeletedUsers.AnyAsync(row => row.Id == userId, cancellationToken))
        {
            return;
        }

        this.database.DeletedUsers.Add(new DeletedSupportUser { Id = userId });
        var match = JsonSerializer.Serialize(new { Messages = new[] { new { AuthorId = userId } } });
        var rows = await this.database.Tickets
            .Where(row => row.AuthorId == userId || EF.Functions.JsonContains(row.State, match))
            .OrderBy(row => row.Id).ToListAsync(cancellationToken);

        var events = new List<IDomainEvent>();
        foreach (var row in rows)
        {
            var ticket = row.Restore();
            ticket.AnonymizeDeletedUser(userId, this.clock.GetUtcNow());
            row.Update(ticket);
            events.AddRange(ticket.PullEvents());
        }

        var intakes = this.database.Intakes.Where(row => row.AuthorId == userId);
        var audioKeys = await intakes.Where(row => row.AudioKey != null).Select(row => row.AudioKey!)
            .ToListAsync(cancellationToken);
        if (audioKeys.Count > 0)
        {
            var endpoint =
                await this.endpoints.GetSendEndpoint(new Uri($"queue:{DeleteSupportAudioConsumer.QueueName}"));
            foreach (var key in audioKeys)
            {
                await endpoint.Send(new DeleteSupportAudio(key), cancellationToken);
            }
        }

        await intakes.ExecuteDeleteAsync(cancellationToken);
        await this.database.TelegramGrants.Where(row => row.AuthorId == userId).ExecuteDeleteAsync(cancellationToken);
        await this.database.Notifications.Where(row => row.AuthorId == userId).ExecuteDeleteAsync(cancellationToken);
        if (rows.Count > 0)
        {
            await this.queue.BoardChangedAsync(cancellationToken);
        }

        await this.database.SaveChangesAsync(cancellationToken);
        await this.outbox.AppendAsync(events, Activity.Current?.Id, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
