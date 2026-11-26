using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Domain.Errors;
using ProductsFlow.Support.Domain.Snapshots;

namespace ProductsFlow.Support.Domain.Entities;

/// <summary>
/// Сообщение обращения с ограничениями редактирования и удаления.
/// </summary>
public sealed class TicketMessage
{
    /// <summary>
    /// Текст, заменяющий содержимое удалённого сообщения.
    /// </summary>
    private const string deletedMessageMarker = "[Сообщение удалено]";

    internal TicketMessage(TicketMessageState s)
    {
        Id = s.Id;
        TicketId = s.TicketId;
        AuthorId = s.AuthorId;
        Body = s.IsDeleted ? deletedMessageMarker : s.Body;
        CreatedAt = s.CreatedAt;
        IsSystem = s.IsSystem;
        IsDeleted = s.IsDeleted;
    }

    /// <summary>
    /// Идентификатор сообщения обращения.
    /// </summary>
    public Guid Id
    {
        get;
    }

    /// <summary>
    /// Идентификатор обращения.
    /// </summary>
    public Guid TicketId
    {
        get;
    }

    /// <summary>
    /// Идентификатор автора; <c>null</c> означает обезличенную или системную запись.
    /// </summary>
    public Guid? AuthorId
    {
        get;
        internal set;
    }

    /// <summary>
    /// Текст сообщения.
    /// </summary>
    public string Body
    {
        get;
        private set;
    }

    /// <summary>
    /// Время создания записи с часовым поясом.
    /// </summary>
    public DateTimeOffset CreatedAt
    {
        get;
    }

    /// <summary>
    /// Признак сообщения, созданного системой.
    /// </summary>
    public bool IsSystem
    {
        get;
    }

    /// <summary>
    /// Признак удаления или обезличивания.
    /// </summary>
    public bool IsDeleted
    {
        get;
        private set;
    }

    internal TicketMessageState Snapshot() => new(Id, TicketId, AuthorId, Body, CreatedAt, IsSystem, IsDeleted);

    internal static Result<string, DomainError> Validate(string value, int max, DomainError error)
    {
        var trimmed = value.Trim();
        return trimmed.Length == 0 || trimmed.Length > max
            ? Result.Failure<string, DomainError>(error)
            : Result.Success<string, DomainError>(trimmed);
    }

    internal UnitResult<DomainError> Edit(string body)
    {
        if (MutabilityError() is { } error)
        {
            return UnitResult.Failure(error);
        }

        var validated = Validate(body, 10000, SupportErrors.InvalidBody());
        if (validated.IsFailure)
        {
            return UnitResult.Failure(validated.Error);
        }

        Body = validated.Value;
        return UnitResult.Success<DomainError>();
    }

    internal UnitResult<DomainError> Delete()
    {
        if (MutabilityError() is { } error)
        {
            return UnitResult.Failure(error);
        }

        Body = deletedMessageMarker;
        IsDeleted = true;
        return UnitResult.Success<DomainError>();
    }

    private DomainError? MutabilityError() =>
        IsSystem ? SupportErrors.Immutable() : IsDeleted ? SupportErrors.AlreadyDeleted() : null;
}
