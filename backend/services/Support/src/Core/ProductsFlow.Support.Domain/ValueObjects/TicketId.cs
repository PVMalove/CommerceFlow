using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Domain.Errors;

namespace ProductsFlow.Support.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор обращения в домене Support (<c>readonly record struct</c>, 0 heap-аллокаций).
/// </summary>
public readonly record struct TicketId : IComparable<TicketId>
{
    /// <summary>
    /// Внутреннее значение идентификатора.
    /// </summary>
    public Guid Value { get; }

    private TicketId(Guid value) => Value = value;

    /// <inheritdoc />
    public int CompareTo(TicketId other) => Value.CompareTo(other.Value);

    /// <summary>
    /// Генерирует новый непустой <see cref="TicketId"/>.
    /// </summary>
    /// <returns>Новый идентификатор обращения.</returns>
    public static TicketId NewId() => new(Guid.NewGuid());

    /// <summary>
    /// Создаёт <see cref="TicketId"/> с проверкой на непустой <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">Идентификатор обращения.</param>
    /// <returns>Валидный <see cref="TicketId"/> либо ошибка валидации.</returns>
    public static Result<TicketId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<TicketId, DomainError>(SupportErrors.InvalidTicketId())
            : Result.Success<TicketId, DomainError>(new TicketId(value));

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}
