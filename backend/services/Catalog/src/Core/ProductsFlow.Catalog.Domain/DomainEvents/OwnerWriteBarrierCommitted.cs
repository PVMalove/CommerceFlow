using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Catalog.Domain.DomainEvents;

/// <summary>Подтверждение, публикуемое только из транзакционного outbox барьера записи.</summary>
/// <param name="UserId">Идентификатор владельца.</param>
/// <param name="OperationId">Идентификатор запроса Identity.</param>
/// <param name="IdentityVersion">Версия запроса в outbox Identity.</param>
/// <param name="Signature">Подпись выделенным ключом протокола.</param>
public sealed record OwnerWriteBarrierCommitted(
    Guid UserId,
    Guid OperationId,
    long IdentityVersion,
    string Signature) : IDomainEvent
{
    /// <inheritdoc />
    public Guid EventId
    {
        get;
    } = Guid.NewGuid();

    /// <inheritdoc />
    public DateTimeOffset OccurredOnUtc
    {
        get;
    } = DateTimeOffset.UtcNow;

    /// <inheritdoc />
    public string EventType => "catalog.owner_write_barrier_committed.v1";

    /// <inheritdoc />
    public string AggregateType => "Owner";

    /// <inheritdoc />
    public Guid AggregateId => UserId;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["user_id"] = UserId,
        ["operation_id"] = OperationId,
        ["identity_version"] = IdentityVersion,
        ["proof"] = Signature
    };
}
