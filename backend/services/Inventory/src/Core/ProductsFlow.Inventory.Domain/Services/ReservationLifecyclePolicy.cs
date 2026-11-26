using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.ValueObjects;

namespace ProductsFlow.Inventory.Domain.Services;

/// <summary>
/// Чистые доменные политики жизненного цикла резервов Inventory (без I/O и скрытых часов).
/// Обеспечивают единую проверку права на выделение/освобождение и детерминированный порядок блокировки строк
/// для предотвращения взаимных блокировок (deadlock) в PostgreSQL.
/// </summary>
public static class ReservationLifecyclePolicy
{
    /// <summary>
    /// Определяет, можно ли выделить резерв на указанный момент времени <paramref name="nowUtc"/>.
    /// </summary>
    /// <param name="reservation">Агрегат резерва.</param>
    /// <param name="nowUtc">Проверяемый момент времени в UTC.</param>
    /// <returns><c>true</c>, если резерв активен и не просрочен.</returns>
    public static bool CanAllocate(Reservation reservation, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        return reservation.CanAllocateAt(nowUtc);
    }

    /// <summary>
    /// Определяет, подлежит ли резерв автоматическому освобождению по TTL-sweep на момент <paramref name="nowUtc"/>.
    /// </summary>
    /// <param name="reservation">Агрегат резерва.</param>
    /// <param name="nowUtc">Проверяемый момент времени в UTC.</param>
    /// <returns><c>true</c>, если резерв активен и истёк.</returns>
    public static bool ShouldExpire(Reservation reservation, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        return reservation.IsExpiredAt(nowUtc);
    }

    /// <summary>
    /// Формирует детерминированный план освобождения подтверждённых строк, отсортированный по <see cref="ReservationLine.ProductId"/>,
    /// чтобы все транзакции брали блокировки <c>FOR UPDATE</c> в едином каноническом порядке без deadlock.
    /// </summary>
    /// <param name="reservation">Агрегат резерва.</param>
    /// <returns>Упорядоченный список подтверждённых строк для освобождения.</returns>
    public static IReadOnlyList<ReservationLine> BuildOrderedReleasePlan(Reservation reservation)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        return reservation.Lines
            .Where(line => line.Status == ReservationLineStatus.Confirmed)
            .OrderBy(line => line.ProductId)
            .ToArray();
    }
}
