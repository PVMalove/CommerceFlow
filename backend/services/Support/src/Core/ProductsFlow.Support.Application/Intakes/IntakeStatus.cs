namespace ProductsFlow.Support.Application.Intakes;

/// <summary>
/// Отражает текущее состояние принятого сообщения.
/// </summary>
public enum IntakeStatus
{
    /// <summary>
    /// Аудио ожидает распознавания.
    /// </summary>
    WaitingForTranscription,

    /// <summary>
    /// Текст готов к созданию обращения.
    /// </summary>
    Ready,

    /// <summary>
    /// Обращение сохранено.
    /// </summary>
    Created,

    /// <summary>
    /// Обработка завершилась ошибкой.
    /// </summary>
    Failed
}
