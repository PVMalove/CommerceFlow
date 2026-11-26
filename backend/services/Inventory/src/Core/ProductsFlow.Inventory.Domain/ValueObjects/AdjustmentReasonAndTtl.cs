using CSharpFunctionalExtensions;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.ValueObjects;

/// <summary>
/// Нормализованная причина ручной корректировки складского остатка (<c>readonly record struct</c>).
/// </summary>
public readonly record struct AdjustmentReason
{
    /// <summary>
    /// Максимальная длина причины корректировки.
    /// </summary>
    public const int MaxLength = 200;

    /// <summary>
    /// Очищенный от крайних пробелов текст причины.
    /// </summary>
    public string Value { get; }

    private AdjustmentReason(string value) => Value = value;

    /// <summary>
    /// Создаёт <see cref="AdjustmentReason"/>, обрезая пробелы и проверяя длину <c>1..200</c>.
    /// </summary>
    /// <param name="raw">Исходная строка причины.</param>
    /// <returns>Валидная причина либо ошибка валидации.</returns>
    public static Result<AdjustmentReason, DomainError> Create(string? raw)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxLength)
        {
            return Result.Failure<AdjustmentReason, DomainError>(InventoryErrors.InvalidAdjustmentReason());
        }

        return Result.Success<AdjustmentReason, DomainError>(new AdjustmentReason(trimmed));
    }

    /// <inheritdoc />
    public override string ToString() => Value;
}

/// <summary>
/// Срок действия резерва в минутах (<c>readonly record struct</c>, диапазон <c>1..1440</c>).
/// </summary>
public readonly record struct ReservationTtl
{
    /// <summary>
    /// Минимально допустимый TTL резерва (1 минута).
    /// </summary>
    public const int MinMinutes = 1;

    /// <summary>
    /// Максимально допустимый TTL резерва (24 часа = 1440 минут).
    /// </summary>
    public const int MaxMinutes = 1440;

    /// <summary>
    /// Срок действия в минутах.
    /// </summary>
    public int Minutes { get; }

    private ReservationTtl(int minutes) => Minutes = minutes;

    /// <summary>
    /// Создаёт <see cref="ReservationTtl"/> с проверкой диапазона <c>1..1440</c> минут.
    /// </summary>
    /// <param name="minutes">Количество минут.</param>
    /// <returns>Валидный TTL либо ошибка валидации.</returns>
    public static Result<ReservationTtl, DomainError> Create(int minutes) =>
        minutes is < MinMinutes or > MaxMinutes
            ? Result.Failure<ReservationTtl, DomainError>(ReservationErrors.InvalidReservationTtl())
            : Result.Success<ReservationTtl, DomainError>(new ReservationTtl(minutes));

    /// <summary>
    /// Преобразует срок действия в <see cref="TimeSpan"/>.
    /// </summary>
    /// <returns>Интервал времени.</returns>
    public TimeSpan ToTimeSpan() => TimeSpan.FromMinutes(Minutes);
}
