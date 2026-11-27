namespace ProductsFlow.Support.Infrastructure.Wire;

/// <summary>
/// Запрашивает создание обращения по сохранённому результату обработки входящего сообщения.
/// </summary>
/// <param name="IntakeId">Идентификатор принятого сообщения. Повтор не создаёт второе обращение.</param>
public sealed record CreateSupportTicket(Guid IntakeId);
