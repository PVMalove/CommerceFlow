using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Order.Persistence.Postgres;

/// <summary>
/// Параметры двухступенчатой очистки <c>idempotency_keys</c> в Order (<c>bff-spec.md</c> §3.1):
/// компактизация отпечатка через 7 суток (сохраняя привязку <c>key_uuid → order_id</c> для <c>GET /orders/checkout-result</c>)
/// и батчевое удаление архивных записей старше 90 суток.
/// </summary>
public sealed class OrderIdempotencyRetentionOptions
{
    /// <summary>Имя секции конфигурации очистки <c>idempotency_keys</c>.</summary>
    public const string SectionName = "OrderIdempotencyRetention";

    /// <summary>Возраст записи в сутках, после которого обнуляется <c>request_fingerprint_v2</c> и проставляется <c>compacted_at</c> (по умолчанию 7).</summary>
    [Range(1, 365)]
    public int CompactAfterDays { get; set; } = 7;

    /// <summary>Возраст записи в сутках, после которого строка полностью удаляется батчами (по умолчанию 90).</summary>
    [Range(7, 3650)]
    public int DeleteAfterDays { get; set; } = 90;
}
