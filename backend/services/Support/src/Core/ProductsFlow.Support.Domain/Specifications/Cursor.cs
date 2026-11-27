namespace ProductsFlow.Support.Domain.Specifications;

/// <summary>
/// Позиция курсорной навигации по времени создания и идентификатору.
/// </summary>
/// <param name="CreatedAt">Время создания записи с часовым поясом.</param>
/// <param name="Id">Идентификатор записи.</param>
public sealed record Cursor(DateTimeOffset CreatedAt, Guid Id);
