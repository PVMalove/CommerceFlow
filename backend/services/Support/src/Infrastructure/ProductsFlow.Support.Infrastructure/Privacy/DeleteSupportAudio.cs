namespace ProductsFlow.Support.Infrastructure.Privacy;

/// <summary>
/// Запрашивает удаление оригинала голосового сообщения из закрытого бакета.
/// </summary>
/// <param name="Key">Внутренний ключ объекта аудио.</param>
public sealed record DeleteSupportAudio(string Key);
