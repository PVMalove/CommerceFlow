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

        const int TicketBatchSize = 100;
        this.database.DeletedUsers.Add(new DeletedSupportUser { Id = userId });
        var match = JsonSerializer.Serialize(new { Messages = new[] { new { AuthorId = userId } } });

        var anyTicketsAnonymized = false;
        Guid? lastTicketId = null;
        while (true)
        {
            var batchQuery = this.database.Tickets
                .Where(row => row.AuthorId == userId || EF.Functions.JsonContains(row.State, match));
            if (lastTicketId is { } cursor)
            {
                batchQuery = batchQuery.Where(row => row.Id.CompareTo(cursor) > 0);
            }

            var batch = await batchQuery
                .OrderBy(row => row.Id)
                .Take(TicketBatchSize)
                .ToListAsync(cancellationToken);

            if (batch.Count == 0)
            {
                break;
            }

            var batchEvents = new List<IDomainEvent>(batch.Count);
            foreach (var row in batch)
            {
                var ticket = row.Restore();
                ticket.AnonymizeDeletedUser(userId, this.clock.GetUtcNow());
                row.Update(ticket);
                batchEvents.AddRange(ticket.PullEvents());
            }

            await this.database.SaveChangesAsync(cancellationToken);
            if (batchEvents.Count > 0)
            {
                await this.outbox.AppendAsync(batchEvents, Activity.Current?.Id, cancellationToken);
            }

            anyTicketsAnonymized = true;
            lastTicketId = batch[^1].Id;
            if (batch.Count < TicketBatchSize)
            {
                break;
            }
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
        if (anyTicketsAnonymized)
        {
            await this.queue.BoardChangedAsync(cancellationToken);
        }

        await this.database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
