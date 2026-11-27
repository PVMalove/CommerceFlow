using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Domain.Errors;
using ProductsFlow.Support.Domain.Snapshots;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Domain.Entities;

/// <summary>
/// Сообщение обращения на базе <see cref="Entity{TId}"/> с ограничениями редактирования и удаления.
/// </summary>
public sealed class TicketMessage : Entity<TicketMessageId>
{
    /// <summary>
    /// Текст, заменяющий содержимое мягко удалённого сообщения.
    /// </summary>
    public const string DeletedMessageMarker = "[Сообщение удалено]";

    internal TicketMessage(TicketMessageState state)
        : base(CreateMessageId(state))
    {
        TicketId = state.TicketId;
        AuthorId = state.AuthorId;
        Body = state.IsDeleted ? DeletedMessageMarker : state.Body;
        CreatedAt = state.CreatedAt;
        IsSystem = state.IsSystem;
        IsDeleted = state.IsDeleted;
    }

    /// <summary>
    /// Строго типизированный идентификатор сообщения.
    /// </summary>
    public TicketMessageId MessageId => base.Id;

    /// <summary>
    /// Идентификатор сообщения обращения (совместимый <see cref="Guid"/>-аксессор).
    /// </summary>
    public new Guid Id => base.Id.Value;

    /// <summary>
    /// Идентификатор обращения.
    /// </summary>
    public Guid TicketId { get; }

    /// <summary>
    /// Идентификатор автора; <c>null</c> означает обезличенную или системную запись.
    /// </summary>
    public Guid? AuthorId { get; internal set; }

    /// <summary>
    /// Текст сообщения.
    /// </summary>
    public string Body { get; private set; }

    /// <summary>
    /// Время создания записи с часовым поясом.
    /// </summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// Признак сообщения, созданного системой.
    /// </summary>
    public bool IsSystem { get; }

    /// <summary>
    /// Признак удаления или обезличивания.
    /// </summary>
    public bool IsDeleted { get; private set; }

    internal TicketMessageState Snapshot() => new(Id, TicketId, AuthorId, Body, CreatedAt, IsSystem, IsDeleted);

    internal static Result<string, DomainError> Validate(string? value, int max, DomainError error)
    {
        var trimmed = (value ?? string.Empty).Trim();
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

        var validated = TicketMessageBody.Create(body, SupportErrors.InvalidBody());
        if (validated.IsFailure)
        {
            return UnitResult.Failure(validated.Error);
        }

        Body = validated.Value.Value;
        return UnitResult.Success<DomainError>();
    }

    internal UnitResult<DomainError> Delete()
    {
        if (MutabilityError() is { } error)
        {
            return UnitResult.Failure(error);
        }

        Body = DeletedMessageMarker;
        IsDeleted = true;
        return UnitResult.Success<DomainError>();
    }

    private DomainError? MutabilityError() =>
        IsSystem ? SupportErrors.Immutable() : IsDeleted ? SupportErrors.AlreadyDeleted() : null;

    private static TicketMessageId CreateMessageId(TicketMessageState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var idResult = TicketMessageId.Create(state.Id);
        if (idResult.IsFailure)
        {
            throw new ArgumentException(idResult.Error.Description, nameof(state));
        }

        return idResult.Value;
    }
}
