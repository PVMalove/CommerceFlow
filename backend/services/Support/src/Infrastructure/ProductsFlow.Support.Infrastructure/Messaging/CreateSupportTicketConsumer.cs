using System.Diagnostics;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Support.Application.Intakes;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Support.Infrastructure.Persistence;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Infrastructure.Wire;

namespace ProductsFlow.Support.Infrastructure.Messaging;

internal sealed class CreateSupportTicketConsumer : IConsumer<CreateSupportTicket>
{
    private readonly SupportDbContext database;
    private readonly TimeProvider clock;
    private readonly ITransactionalEventOutbox outbox;

    public CreateSupportTicketConsumer(SupportDbContext database, TimeProvider clock, ITransactionalEventOutbox outbox)
    {
        this.database = database;
        this.clock = clock;
        this.outbox = outbox;
    }

    public async Task Consume(ConsumeContext<CreateSupportTicket> context)
    {
        var cancellationToken = context.CancellationToken;
        var intakeId = context.Message.IntakeId;
        var claimed = await this.database.Intakes
            .Where(row => row.Id == intakeId && row.Status == IntakeStatus.Ready)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Status, IntakeStatus.Created),
                cancellationToken);
        if (claimed == 0)
        {
            return;
        }

        var intake = await this.database.Intakes.SingleAsync(row => row.Id == intakeId, cancellationToken);
        var ticket = Ticket.Create(intake.AuthorId, intake.Subject, intake.Text!, this.clock.GetUtcNow());
        if (ticket.IsSuccess)
        {
            var row = SupportTicketRow.Create(ticket.Value);
            this.database.Tickets.Add(row);
            intake.TicketId = row.Id;
            var endpoint = await context.GetSendEndpoint(new Uri($"queue:{SupportTicketQueue.BoardName}"));
            await endpoint.Send(new SupportBoardChanged(), cancellationToken);
        }
        else
        {
            intake.Status = IntakeStatus.Failed;
            intake.FailureCode = "invalid_ticket";
        }

        intake.Text = null;
        if (intake.TelegramChatId is { } chatId)
        {
            this.database.Notifications.Add(new SupportNotificationRow
            {
                IntakeId = intake.Id,
                AuthorId = intake.AuthorId,
                ChatId = chatId,
                TicketId = intake.TicketId,
                AvailableAt = this.clock.GetUtcNow()
            });
        }

        await this.database.SaveChangesAsync(cancellationToken);
        if (ticket.IsSuccess)
        {
            await this.outbox.AppendAsync(ticket.Value.PullEvents(), Activity.Current?.Id, cancellationToken);
        }
    }
}
