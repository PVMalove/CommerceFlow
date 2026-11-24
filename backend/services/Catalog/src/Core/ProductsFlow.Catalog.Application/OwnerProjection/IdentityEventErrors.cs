using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Application.OwnerProjection;

/// <summary>
/// Безопасные ошибки события Identity без исходного тела и значений заголовков.
/// </summary>
public static class IdentityEventErrors
{
    /// <summary>
    /// Возвращает отказ при неизвестном типе, некорректном номере outbox или повреждённом теле события.
    /// </summary>
    /// <returns>Ошибка с кодом <c>INVALID_IDENTITY_EVENT</c>.</returns>
    public static DomainError InvalidEvent() =>
        DomainError.Validation("INVALID_IDENTITY_EVENT", "Некорректное событие Identity");
}
