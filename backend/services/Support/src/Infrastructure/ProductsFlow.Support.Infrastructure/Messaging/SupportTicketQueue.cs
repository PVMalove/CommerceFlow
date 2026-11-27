using MassTransit;
using ProductsFlow.Support.Infrastructure.Wire;

namespace ProductsFlow.Support.Infrastructure.Messaging;

internal sealed class SupportTicketQueue
{
    public const string Name = "productsflow-support-create-ticket";
    public const string BoardName = "productsflow-support-board-signal";

    private readonly ISendEndpointProvider endpoints;

    public SupportTicketQueue(ISendEndpointProvider endpoints)
    {
        this.endpoints = endpoints;
    }

    public async Task CreateAsync(Guid intakeId, CancellationToken cancellationToken)
    {
        var endpoint = await this.endpoints.GetSendEndpoint(new Uri($"queue:{Name}"));
        await endpoint.Send(new CreateSupportTicket(intakeId), cancellationToken);
    }

    public async Task BoardChangedAsync(CancellationToken cancellationToken)
    {
        var endpoint = await this.endpoints.GetSendEndpoint(new Uri($"queue:{BoardName}"));
        await endpoint.Send(new SupportBoardChanged(), cancellationToken);
    }
}
