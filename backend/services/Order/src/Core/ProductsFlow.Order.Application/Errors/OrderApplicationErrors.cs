using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Order.Application.Errors;

/// <summary>
/// Централизованные фабрики прикладных ошибок микросервиса Order с устойчивыми <c>snake_case</c>-кодами контракта.
/// </summary>
public static class OrderApplicationErrors
{
    /// <summary>
    /// Возвращает ошибку невалидного или отсутствующего субъекта запроса.
    /// </summary>
    /// <returns>Ошибка валидации <c>invalid_actor</c>.</returns>
    public static DomainError InvalidActor() =>
        DomainError.Validation("invalid_actor",
            "Требуется аутентифицированный пользователь с непустым идентификатором.", "actor");

    /// <summary>
    /// Возвращает ошибку отсутствия заказа с указанным идентификатором.
    /// </summary>
    /// <returns>Ошибка <c>order_not_found</c>.</returns>
    public static DomainError OrderNotFound() =>
        DomainError.NotFound("order_not_found", "Заказ не найден.");

    /// <summary>
    /// Возвращает ошибку отказа в доступе к чужому заказу.
    /// </summary>
    /// <returns>Ошибка <c>order_forbidden</c>.</returns>
    public static DomainError OrderForbidden() =>
        DomainError.Forbidden("order_forbidden", "Доступ к заказу разрешён только его владельцу или администратору.");

    /// <summary>
    /// Возвращает ошибку невозможности отменить заказ на текущем этапе саги.
    /// </summary>
    /// <returns>Ошибка конфликта <c>order_cannot_be_cancelled</c>.</returns>
    public static DomainError OrderCannotBeCancelled() =>
        DomainError.Conflict("order_cannot_be_cancelled",
            "Заказ нельзя отменить после начала списания либо завершения.");

    /// <summary>
    /// Возвращает ошибку отсутствия корзины пользователя.
    /// </summary>
    /// <returns>Ошибка <c>cart_not_found</c>.</returns>
    public static DomainError CartNotFound() =>
        DomainError.NotFound("cart_not_found", "Корзина пользователя не найдена.");

    /// <summary>
    /// Возвращает ошибку некорректного списка подтверждённых товаров от склада.
    /// </summary>
    /// <returns>Ошибка валидации <c>invalid_reservation_result</c>.</returns>
    public static DomainError InvalidReservationResult() =>
        DomainError.Validation("invalid_reservation_result",
            "Набор подтверждённых товаров не может быть null или содержать пустые идентификаторы.");

    /// <summary>
    /// Возвращает ошибку некорректных параметров ответа авторизации PSP.
    /// </summary>
    /// <returns>Ошибка валидации <c>invalid_authorization_result</c>.</returns>
    public static DomainError InvalidAuthorizationResult() =>
        DomainError.Validation("invalid_authorization_result",
            "При успешной авторизации требуется непустой идентификатор авторизации PSP.");

    /// <summary>
    /// Возвращает ошибку некорректных параметров ответа списания PSP.
    /// </summary>
    /// <returns>Ошибка валидации <c>invalid_capture_result</c>.</returns>
    public static DomainError InvalidCaptureResult() =>
        DomainError.Validation("invalid_capture_result",
            "Для завершения списания требуются непустые идентификаторы заказа, авторизации и causation.");

    /// <summary>
    /// Возвращает ошибку неприменимого перехода состояния саги.
    /// </summary>
    /// <returns>Ошибка конфликта <c>saga_transition_rejected</c>.</returns>
    public static DomainError SagaTransitionRejected() =>
        DomainError.Conflict("saga_transition_rejected", "Переход саги не применим к текущему состоянию заказа.");
}
