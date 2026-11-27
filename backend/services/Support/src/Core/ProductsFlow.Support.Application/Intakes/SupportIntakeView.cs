namespace ProductsFlow.Support.Application.Intakes;

/// <summary>
/// Описывает состояние принятого сообщения, доступное его автору.
/// </summary>
/// <param name="Id">Идентификатор заявленной операции.</param>
/// <param name="Status">Состояние обработки.</param>
/// <param name="TicketId">Идентификатор созданного обращения.</param>
/// <param name="FailureCode">Устойчивый код окончательной ошибки.</param>
public sealed record SupportIntakeView(Guid Id, IntakeStatus Status, Guid? TicketId, string? FailureCode);
