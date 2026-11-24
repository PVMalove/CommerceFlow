using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Catalog.Application.OwnerProjection;

/// <summary>
/// Команда применения входящего события Identity к транзакционному inbox и проекции владельца.
/// </summary>
/// <param name="Message">Входящая доставка из брокера сообщений.</param>
public sealed record ApplyIdentityEventCommand(IncomingEvent Message) : ICommand;
