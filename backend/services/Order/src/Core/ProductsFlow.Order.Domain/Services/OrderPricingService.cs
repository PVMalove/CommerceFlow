using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Services;

/// <summary>
/// Доменный сервис точного расчёта итоговой стоимости заказа на <see cref="decimal"/> (<see cref="Money"/>)
/// и безопасной конвертации итоговой суммы авторизации в целые копейки для платёжного шлюза.
/// </summary>
public static class OrderPricingService
{
    /// <summary>
    /// Вычисляет точную итоговую сумму набора строк заказа в рублях (<see cref="Money"/>) с защитой от переполнения.
    /// </summary>
    /// <param name="lines">Подтверждённые или исходные строки заказа.</param>
    /// <returns>Итоговая сумма заказа либо ошибка <c>money_overflow</c> / <c>invalid_money</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="lines"/> равен <c>null</c>.</exception>
    public static Result<Money, DomainError> CalculateTotal(IReadOnlyList<OrderLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var total = Money.Zero;
        for (var index = 0; index < lines.Count; index++)
        {
            var lineTotal = lines[index].LineTotal();
            if (lineTotal.IsFailure)
            {
                return lineTotal;
            }

            var accumulated = total.Add(lineTotal.Value);
            if (accumulated.IsFailure)
            {
                return accumulated;
            }

            total = accumulated.Value;
        }

        return Result.Success<Money, DomainError>(total);
    }

    /// <summary>
    /// Вычисляет итоговую сумму авторизации заказа в целых копейках (<see cref="MidpointRounding.AwayFromZero"/>)
    /// без необработанных исключений переполнения.
    /// </summary>
    /// <param name="lines">Строки заказа.</param>
    /// <returns>Итоговая сумма в копейках либо доменная ошибка переполнения.</returns>
    public static Result<long, DomainError> CalculateAuthorizationAmountKopecks(IReadOnlyList<OrderLine> lines)
    {
        var total = CalculateTotal(lines);
        return total.IsFailure
            ? Result.Failure<long, DomainError>(total.Error)
            : total.Value.ToKopecks();
    }
}
