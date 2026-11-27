namespace ProductsFlow.Support.Domain.Enums;

/// <summary>
/// Допустимые категории участников доменных операций микросервиса Support.
/// </summary>
public static class SupportActorCategory
{
    /// <summary>
    /// Обычный пользователь, автор обращения.
    /// </summary>
    public const string User = "user";

    /// <summary>
    /// Оператор или администратор поддержки.
    /// </summary>
    public const string Admin = "admin";

    /// <summary>
    /// Системный процесс (обезличивание удалённого пользователя, фоновые задания).
    /// </summary>
    public const string System = "system";

    /// <summary>
    /// Проверяет, является ли строка известной категорией участника.
    /// </summary>
    /// <param name="category">Проверяемая категория.</param>
    /// <returns><c>true</c> для <c>user</c>, <c>admin</c> и <c>system</c>; иначе <c>false</c>.</returns>
    public static bool IsValid(string? category) =>
        string.Equals(category, User, StringComparison.Ordinal)
        || string.Equals(category, Admin, StringComparison.Ordinal)
        || string.Equals(category, System, StringComparison.Ordinal);
}
