namespace ProductsFlow.Catalog.Domain.ValueObjects;

/// <summary>
/// Права и идентификатор посетителя каталога (живёт на стеке, 0 аллокаций в куче).
/// </summary>
/// <param name="UserId">Идентификатор аутентифицированного пользователя либо <c>null</c> для анонимного посетителя.</param>
/// <param name="IsAdmin">Подтверждённый признак полномочий активного администратора.</param>
public readonly record struct Viewer(OwnerId? UserId, bool IsAdmin)
{
    /// <summary>
    /// Анонимный посетитель публичной витрины.
    /// </summary>
    public static readonly Viewer Anonymous = new(null, false);
}
