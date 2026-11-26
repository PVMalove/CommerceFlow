using CSharpFunctionalExtensions;
using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор строки резерва (<c>readonly record struct</c>).
/// </summary>
public readonly record struct ReservationLineId : IComparable<ReservationLineId>
{
    /// <summary>
    /// Внутреннее значение идентификатора строки.
    /// </summary>
    public Guid Value { get; }

    private ReservationLineId(Guid value) => Value = value;

    /// <inheritdoc />
    public int CompareTo(ReservationLineId other) => Value.CompareTo(other.Value);

    /// <summary>
    /// Генерирует новый непустой <see cref="ReservationLineId"/>.
    /// </summary>
    /// <returns>Новый идентификатор строки резерва.</returns>
    public static ReservationLineId NewId() => new(Guid.NewGuid());

    /// <summary>
    /// Создаёт <see cref="ReservationLineId"/> с проверкой на непустой <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">Идентификатор строки.</param>
    /// <returns>Валидный <see cref="ReservationLineId"/> либо ошибка валидации.</returns>
    public static Result<ReservationLineId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<ReservationLineId, DomainError>(ReservationLineErrors.InvalidLine())
            : Result.Success<ReservationLineId, DomainError>(new ReservationLineId(value));

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}
