using ProductsFlow.Identity.Domain.ValueObjects;

namespace ProductsFlow.Identity.Domain.Snapshots;

/// <summary>
/// Снимок пользователя для восстановления без повторного выполнения операций.
/// </summary>
/// <param name="Id">Идентификатор записи.</param>
/// <param name="Email">Проверенный адрес электронной почты пользователя.</param>
/// <param name="PasswordHash">Хеш пароля; исходный пароль не хранится.</param>
/// <param name="Role">Роль участника, определяющая доступные операции.</param>
/// <param name="IsActive">Признак активности записи.</param>
/// <param name="IsDeleted">Признак удаления или обезличивания.</param>
public sealed record UserState(Guid Id, Email Email, string PasswordHash, Role Role, bool IsActive, bool IsDeleted)
{
    /// <summary>Операция, ожидающая барьер Catalog и отзыв Keycloak.</summary>
    public Guid? PendingDeactivationId
    {
        get;
        init;
    }

    /// <summary>Операция, ожидающая подтверждение включения профиля в Keycloak.</summary>
    public Guid? PendingReactivationId
    {
        get;
        init;
    }

    /// <summary>Ревизия хранилища для обнаружения устаревших мутаций.</summary>
    public long Version
    {
        get;
        init;
    }

    /// <inheritdoc />
    public override string ToString() =>
        $"UserState {{ Id = {Id}, Role = {Role}, IsActive = {IsActive}, IsDeleted = {IsDeleted} }}";
}
