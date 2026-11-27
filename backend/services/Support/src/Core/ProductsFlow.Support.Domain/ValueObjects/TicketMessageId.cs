using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Domain.Errors;

namespace ProductsFlow.Support.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор сообщения обращения (<c>readonly record struct</c>, 0 heap-аллокаций).
/// </summary>
public readonly record struct TicketMessageId : IComparable<TicketMessageId>
{
    /// <summary>
    /// Внутреннее значение идентификатора.
    /// </summary>
    public Guid Value { get; }

    private TicketMessageId(Guid value) => Value = value;

    /// <inheritdoc />
    public int CompareTo(TicketMessageId other) => Value.CompareTo(other.Value);

    /// <summary>
    /// Генерирует новый непустой <see cref="TicketMessageId"/>.
    /// </summary>
    /// <returns>Новый идентификатор сообщения.</returns>
    public static TicketMessageId NewId() => new(Guid.NewGuid());

    /// <summary>
    /// Создаёт <see cref="TicketMessageId"/> с проверкой на непустой <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">Идентификатор сообщения.</param>
    /// <returns>Валидный <see cref="TicketMessageId"/> либо ошибка валидации.</returns>
    public static Result<TicketMessageId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<TicketMessageId, DomainError>(SupportErrors.InvalidMessageId())
            : Result.Success<TicketMessageId, DomainError>(new TicketMessageId(value));

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}
