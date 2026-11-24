using System.Text.Json;
using ProductsFlow.Catalog.Application.OwnerProjection;
using ProductsFlow.Catalog.Application.Search;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Catalog.Host.SearchWorker;

/// <summary>
/// Разбирает входящие сообщения RabbitMQ (<c>product.*.v2</c> и <c>user.*.v1</c>) для поискового индекса OpenSearch
/// через <see cref="System.Text.Json"/> Source Generation с лимитом тела 64 КБ и <c>MaxDepth = 16</c>.
/// </summary>
public sealed class CatalogSearchEventParser(IdentityEventParser identityParser)
{
    private const int MaxPayloadBytes = 64 * 1024;

    /// <summary>
    /// Типизированный результат разбора события поиска.
    /// </summary>
    /// <param name="Snapshot">Снимок товара для индексации либо <c>null</c>.</param>
    /// <param name="Tombstone">Tombstone-событие удаления товара либо <c>null</c>.</param>
    /// <param name="OwnerState">Обновление активности владельца либо <c>null</c>.</param>
    /// <param name="Ignored"><c>true</c>, если событие легально игнорируется (например, <c>user.password_changed.v1</c>).</param>
    public sealed record ParsedSearchEvent(
        ProductSearchSnapshot? Snapshot = null,
        ProductSearchTombstone? Tombstone = null,
        OwnerSearchState? OwnerState = null,
        bool Ignored = false);

    /// <summary>
    /// Валидирует и преобразует входящее событие RabbitMQ в типизированное действие OpenSearch.
    /// </summary>
    /// <param name="message">Входящее сообщение AMQP.</param>
    /// <returns>Результат разбора события.</returns>
    /// <exception cref="InvalidDataException">Полезная нагрузка превышает 64 КБ, повреждена или не соответствует контракту.</exception>
    public ParsedSearchEvent Parse(IncomingEvent message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Body.Length == 0 || message.Body.Length > MaxPayloadBytes)
        {
            throw new InvalidDataException("Search event payload is empty or exceeds 64 KB limit.");
        }

        if (IdentityEventParser.TryParseKind(message.EventType, out _))
        {
            return ParseIdentityEvent(message);
        }

        return message.EventType switch
        {
            "product.created.v2" or "product.updated.v2" or "product.activated.v2" or "product.deactivated.v2"
                => ParseProductSnapshot(message),
            "product.deleted.v2"
                => ParseProductTombstone(message),
            _ => new ParsedSearchEvent(Ignored: true)
        };
    }

    private ParsedSearchEvent ParseIdentityEvent(IncomingEvent message)
    {
        var header = identityParser.Header(message);
        if (header.IsFailure)
        {
            throw new InvalidDataException($"Invalid identity event header '{message.EventType}'.");
        }

        var change = identityParser.Body(header.Value, message.Body);
        if (change.IsFailure)
        {
            throw new InvalidDataException($"Invalid identity event body for '{message.EventType}'.");
        }

        if (!change.Value.IsActive.HasValue)
        {
            return new ParsedSearchEvent(Ignored: true);
        }

        return new ParsedSearchEvent(
            OwnerState: new OwnerSearchState(
                change.Value.UserId,
                change.Value.IsActive.Value,
                header.Value.MessageId));
    }

    private static ParsedSearchEvent ParseProductSnapshot(IncomingEvent message)
    {
        var dto = DeserializeProductDto(message.Body.Span);
        var productId = dto.ProductId ?? dto.Id ?? Guid.Empty;
        var userId = dto.UserId ?? Guid.Empty;
        var searchRevision = dto.SearchRevision ?? 0;

        if (productId == Guid.Empty
            || userId == Guid.Empty
            || searchRevision < 1
            || string.IsNullOrWhiteSpace(dto.Name)
            || string.IsNullOrWhiteSpace(dto.Category)
            || !dto.Price.HasValue
            || dto.Price.Value < 0m)
        {
            throw new InvalidDataException($"Malformed product search snapshot for '{message.EventType}'.");
        }

        var isActive = message.EventType switch
        {
            "product.activated.v2" => true,
            "product.deactivated.v2" => false,
            _ => dto.IsActive ?? true
        };

        var createdAt = dto.CreatedAtUtc ?? dto.CreatedAt ?? dto.OccurredAt ?? DateTimeOffset.UtcNow;

        return new ParsedSearchEvent(
            Snapshot: new ProductSearchSnapshot(
                productId,
                userId,
                dto.Name,
                dto.Description ?? string.Empty,
                dto.Category,
                dto.Price.Value,
                isActive,
                searchRevision,
                createdAt.ToUniversalTime()) { TenantId = dto.TenantId });
    }

    private static ParsedSearchEvent ParseProductTombstone(IncomingEvent message)
    {
        var dto = DeserializeProductDto(message.Body.Span);
        var productId = dto.ProductId ?? dto.Id ?? Guid.Empty;
        var userId = dto.UserId ?? Guid.Empty;
        var searchRevision = dto.SearchRevision ?? 0;

        if (productId == Guid.Empty || userId == Guid.Empty || searchRevision < 1)
        {
            throw new InvalidDataException("Malformed product.deleted.v2 tombstone payload.");
        }

        return new ParsedSearchEvent(
            Tombstone: new ProductSearchTombstone(productId, userId, searchRevision) { TenantId = dto.TenantId });
    }

    private static ProductEventPayloadDto DeserializeProductDto(ReadOnlySpan<byte> utf8Payload)
    {
        try
        {
            return JsonSerializer.Deserialize(utf8Payload, CatalogSearchEventJsonContext.Default.ProductEventPayloadDto)
                   is { } dto && dto.TenantId != Guid.Empty
                ? dto
                : throw new InvalidDataException("Product event carries invalid tenant data.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Product event JSON is malformed.", exception);
        }
    }
}
