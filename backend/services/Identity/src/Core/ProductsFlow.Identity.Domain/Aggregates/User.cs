using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Domain.DomainEvents;
using ProductsFlow.Identity.Domain.Snapshots;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Domain.Aggregates;

/// <summary>
/// Корень агрегата учётной записи; контролирует активацию, роль, пароль и обезличивание.
/// </summary>
public sealed class User
{
    private readonly List<UserEvent> events = [];

    private User(UserState state)
    {
        Id = state.Id;
        Email = state.Email;
        PasswordHash = state.PasswordHash;
        Role = state.Role;
        IsActive = state.IsActive;
        IsDeleted = state.IsDeleted;
        PendingDeactivationId = state.PendingDeactivationId;
        PendingReactivationId = state.PendingReactivationId;
        Version = state.Version;
    }

    /// <summary>Идентификатор пользователя.</summary>
    public Guid Id { get; }

    /// <summary>Проверенный адрес электронной почты пользователя.</summary>
    public Email Email { get; private set; }

    /// <summary>Хеш пароля; исходный пароль не хранится.</summary>
    public string PasswordHash { get; private set; }

    /// <summary>Роль участника, определяющая доступные операции.</summary>
    public Role Role { get; private set; }

    /// <summary>Признак активности записи.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Признак удаления или обезличивания.</summary>
    public bool IsDeleted { get; private set; }

    /// <summary>Операция, ожидающая подтверждения барьера Catalog и отзыва Keycloak.</summary>
    public Guid? PendingDeactivationId { get; private set; }

    /// <summary>Операция, ожидающая подтверждения включения профиля в Keycloak.</summary>
    public Guid? PendingReactivationId { get; private set; }

    /// <summary>Ревизия сохранённого состояния.</summary>
    public long Version { get; private set; }

    /// <summary>Накопленные доменные события; чтение не очищает буфер.</summary>
    public IReadOnlyList<UserEvent> Events => this.events.AsReadOnly();

    /// <summary>
    /// Возвращает накопленные события и очищает их внутренний буфер.
    /// </summary>
    /// <returns>Снимок накопленных событий; пустая коллекция при отсутствии событий. Буфер агрегата очищается.</returns>
    public IReadOnlyList<UserEvent> PullEvents()
    {
        var drained = this.events.ToArray();
        this.events.Clear();
        return drained;
    }

    /// <summary>Принимает новую ревизию после записи и очищает записанные события.</summary>
    /// <param name="version">Новая ревизия хранилища.</param>
    public void AcceptChanges(long version)
    {
        Version = version;
        this.events.Clear();
    }

    /// <summary>
    /// Создаёт активного пользователя с обычной ролью и событием регистрации.
    /// </summary>
    /// <param name="email">Проверенный адрес электронной почты.</param>
    /// <param name="passwordHash">Готовый хеш пароля.</param>
    /// <param name="occurredAtUtc">Опциональное явное время события в UTC.</param>
    /// <returns>Новый активный пользователь с обычной ролью и событием регистрации.</returns>
    public static User Register(Email email, string passwordHash, DateTimeOffset? occurredAtUtc = null)
    {
        var user = new User(new UserState(Guid.NewGuid(), email, passwordHash, Role.User, true, false));
        user.events.Add(new UserEvent(UserEventType.Registered.Name, user.Id, email.Value)
        {
            OccurredOnUtc = occurredAtUtc ?? TimeProvider.System.GetUtcNow()
        });
        return user;
    }

    /// <summary>
    /// Восстанавливает агрегат из доверенного снимка без повторного создания событий.
    /// </summary>
    /// <param name="state">Доверенный снимок сохранённого состояния агрегата.</param>
    /// <returns>Восстановленный агрегат без накопленных событий прежних операций.</returns>
    public static User Reconstitute(UserState state) => new(state);

    /// <summary>
    /// Возвращает снимок состояния, необходимый для восстановления агрегата.
    /// </summary>
    /// <returns>Снимок текущих полей; его создание не очищает события.</returns>
    public UserState Snapshot() => new(Id, Email, PasswordHash, Role, IsActive, IsDeleted)
    {
        PendingDeactivationId = PendingDeactivationId,
        PendingReactivationId = PendingReactivationId,
        Version = Version
    };

    /// <summary>
    /// Заменяет хеш пароля активного пользователя и создаёт событие изменения.
    /// </summary>
    /// <param name="hash">Готовый хеш пароля; исходный пароль здесь не передаётся.</param>
    /// <param name="occurredAtUtc">Опциональное явное время события в UTC.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> ChangePassword(string hash, DateTimeOffset? occurredAtUtc = null)
    {
        if (!IsActive)
        {
            return UnitResult.Failure(UserErrors.UserDeactivated());
        }

        PasswordHash = hash;
        this.events.Add(new UserEvent(UserEventType.PasswordChanged.Name, Id)
        {
            OccurredOnUtc = occurredAtUtc ?? TimeProvider.System.GetUtcNow()
        });
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Закрывает выдачу полномочий и ставит операцию в ожидание барьера записи Catalog.
    /// </summary>
    /// <param name="occurredAtUtc">Опциональное явное время события в UTC.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> Deactivate(DateTimeOffset? occurredAtUtc = null)
    {
        if (PendingDeactivationId.HasValue)
        {
            return UnitResult.Success<DomainError>();
        }

        if (PendingReactivationId.HasValue)
        {
            return UnitResult.Failure(UserErrors.ReactivationPending());
        }

        if (!IsActive)
        {
            return UnitResult.Failure(UserErrors.AlreadyDeactivated());
        }

        IsActive = false;
        PendingDeactivationId = Guid.NewGuid();
        this.events.Add(new UserEvent(UserEventType.DeactivationRequested.Name, Id)
        {
            OperationId = PendingDeactivationId,
            OccurredOnUtc = occurredAtUtc ?? TimeProvider.System.GetUtcNow()
        });
        return UnitResult.Success<DomainError>();
    }

    /// <summary>Завершает ожидающую операцию по подтверждённому идентификатору.</summary>
    /// <param name="operationId">Идентификатор ожидающей деактивации.</param>
    /// <param name="occurredAtUtc">Опциональное явное время события в UTC.</param>
    /// <returns><c>true</c>, если операция подтверждена; иначе <c>false</c>.</returns>
    public bool ConfirmDeactivation(Guid operationId, DateTimeOffset? occurredAtUtc = null)
    {
        if (PendingDeactivationId != operationId)
        {
            return false;
        }

        PendingDeactivationId = null;
        this.events.Add(new UserEvent(UserEventType.Deactivated.Name, Id)
        {
            OperationId = operationId,
            OccurredOnUtc = occurredAtUtc ?? TimeProvider.System.GetUtcNow()
        });
        return true;
    }

    /// <summary>
    /// Запускает согласованную реактивацию; профиль остаётся неактивным до подтверждения включения в Keycloak.
    /// </summary>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> RequestReactivation()
    {
        if (IsDeleted)
        {
            return UnitResult.Failure(UserErrors.UserDeleted());
        }

        if (PendingDeactivationId.HasValue)
        {
            return UnitResult.Failure(UserErrors.DeactivationPending());
        }

        if (PendingReactivationId.HasValue)
        {
            return UnitResult.Success<DomainError>();
        }

        if (IsActive)
        {
            return UnitResult.Failure(UserErrors.AlreadyActive());
        }

        PendingReactivationId = Guid.NewGuid();
        return UnitResult.Success<DomainError>();
    }

    /// <summary>Завершает ожидающую реактивацию после подтверждения Keycloak и публикует <c>user.activated.v1</c>.</summary>
    /// <param name="operationId">Идентификатор ожидающей реактивации.</param>
    /// <param name="occurredAtUtc">Опциональное явное время события в UTC.</param>
    /// <returns><c>true</c>, если операция подтверждена; иначе <c>false</c>.</returns>
    public bool ConfirmReactivation(Guid operationId, DateTimeOffset? occurredAtUtc = null)
    {
        if (PendingReactivationId != operationId || IsDeleted || IsActive)
        {
            return false;
        }

        PendingReactivationId = null;
        IsActive = true;
        this.events.Add(new UserEvent(UserEventType.Activated.Name, Id)
        {
            OperationId = operationId,
            OccurredOnUtc = occurredAtUtc ?? TimeProvider.System.GetUtcNow()
        });
        return true;
    }

    /// <summary>
    /// Активирует пользователя, если учётная запись не удалена и ещё не активна.
    /// </summary>
    /// <param name="occurredAtUtc">Опциональное явное время события в UTC.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> Activate(DateTimeOffset? occurredAtUtc = null)
    {
        if (IsDeleted)
        {
            return UnitResult.Failure(UserErrors.UserDeleted());
        }

        if (PendingDeactivationId.HasValue)
        {
            return UnitResult.Failure(UserErrors.DeactivationPending());
        }

        if (PendingReactivationId.HasValue)
        {
            return UnitResult.Failure(UserErrors.ReactivationPending());
        }

        if (IsActive)
        {
            return UnitResult.Failure(UserErrors.AlreadyActive());
        }

        IsActive = true;
        this.events.Add(new UserEvent(UserEventType.Activated.Name, Id)
        {
            OccurredOnUtc = occurredAtUtc ?? TimeProvider.System.GetUtcNow()
        });
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Необратимо обезличивает учётную запись, освобождает email и создаёт событие удаления.
    /// </summary>
    /// <param name="occurredAtUtc">Опциональное явное время события в UTC.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> Delete(DateTimeOffset? occurredAtUtc = null)
    {
        if (IsDeleted)
        {
            return UnitResult.Failure(UserErrors.AlreadyDeleted());
        }

        if (PendingDeactivationId.HasValue)
        {
            return UnitResult.Failure(UserErrors.DeactivationPending());
        }

        if (PendingReactivationId.HasValue)
        {
            return UnitResult.Failure(UserErrors.ReactivationPending());
        }

        Email = Email.Create($"deleted-{Id:D}@tombstone.invalid").Value;
        PasswordHash = "!deleted-account!";
        IsActive = false;
        IsDeleted = true;
        this.events.Add(new UserEvent(UserEventType.Deleted.Name, Id)
        {
            OccurredOnUtc = occurredAtUtc ?? TimeProvider.System.GetUtcNow()
        });
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Изменяет роль пользователя и создаёт событие; прежняя роль возвращает конфликт.
    /// </summary>
    /// <param name="role">Назначаемая роль участника.</param>
    /// <param name="occurredAtUtc">Опциональное явное время события в UTC.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> ChangeRole(Role role, DateTimeOffset? occurredAtUtc = null)
    {
        if (Role == role)
        {
            return UnitResult.Failure(UserErrors.RoleUnchanged());
        }

        Role = role;
        this.events.Add(new UserEvent(UserEventType.RoleChanged.Name, Id, Role: role)
        {
            OccurredOnUtc = occurredAtUtc ?? TimeProvider.System.GetUtcNow()
        });
        return UnitResult.Success<DomainError>();
    }
}
