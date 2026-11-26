using System.Globalization;
using System.Text.Json;
using ProductsFlow.Catalog.Application.OwnerProjection;
using ProductsFlow.Catalog.Application.ReadModels.Projections;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Catalog.Host.ReadModelWorker;

/// <summary>
/// Разбирает входящие сообщения RabbitMQ из всех 4 микросервисов (<c>Catalog</c>, <c>Identity</c>, <c>Inventory</c>, <c>Order</c>)
/// через <see cref="System.Text.Json"/> Source Generation с лимитом тела 64 КБ и <c>MaxDepth = 16</c>.
/// </summary>
public sealed class CatalogReadModelEventParser(IdentityEventParser identityParser)
{
    private const int MaxPayloadBytes = 64 * 1024;

    /// <summary>
    /// Типизированное действие обновления изображения в карточке Read-Model.
    /// </summary>
    /// <param name="ProductId">Идентификатор товара.</param>
    /// <param name="ImageS3Key">Ключ объекта в S3/MinIO либо <c>null</c> при удалении.</param>
    /// <param name="ImageUpdatedAtUtc">Время обновления метаданных изображения либо <c>null</c>.</param>
    public sealed record ImageMetadataProjection(
        ProductId ProductId,
        string? ImageS3Key,
        DateTimeOffset? ImageUpdatedAtUtc)
    {
        /// <summary>Tenant изображения.</summary>
        public Guid? TenantId
        {
            get;
            init;
        }
    }

    /// <summary>
    /// Типизированное действие обновления роли/активности владельца в карточках Read-Model.
    /// </summary>
    /// <param name="OwnerId">Идентификатор владельца.</param>
    /// <param name="Role">Новая роль либо <c>null</c>.</param>
    /// <param name="IsActive">Новая активность либо <c>null</c>.</param>
    /// <param name="OutboxVersion">Монотонный watermark события Identity.</param>
    public sealed record OwnerStateProjection(OwnerId OwnerId, string? Role, bool? IsActive, long OutboxVersion);

    /// <summary>
    /// Унифицированный результат разбора входящего события кросс-сервисной витрины.
    /// </summary>
    public sealed record ParsedReadModelEvent(
        ProjectProductCatalogSnapshotCommand? CatalogSnapshot = null,
        ImageMetadataProjection? ImageMetadata = null,
        OwnerStateProjection? OwnerState = null,
        ProjectInventoryStockCommand? InventoryStock = null,
        IReadOnlyList<ProjectOrderSalesCommand>? OrderSales = null,
        bool Ignored = false);

    /// <summary>
    /// Валидирует и преобразует AMQP-сообщение в типизированную команду проекции Read-Model.
    /// </summary>
    /// <param name="message">Входящее сообщение RabbitMQ.</param>
    /// <returns>Разобранное действие проекции либо маркер легального игнорирования.</returns>
    /// <exception cref="InvalidDataException">Полезная нагрузка превышает лимит или нарушает контракт.</exception>
    public ParsedReadModelEvent Parse(IncomingEvent message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Body.Length == 0 || message.Body.Length > MaxPayloadBytes)
        {
            throw new InvalidDataException("Read-Model event payload is empty or exceeds 64 KB limit.");
        }

        if (IdentityEventParser.TryParseKind(message.EventType, out _))
        {
            return ParseIdentity(message);
        }

        return message.EventType switch
        {
            "product.created.v2" or "product.updated.v2" or "product.activated.v2" or "product.deactivated.v2"
                => ParseProductSnapshot(message),
            "product.deleted.v2"
                => ParseProductTombstone(message),
            "product.image_updated.v2" or "product.image_deleted.v2"
                => ParseProductImage(message),
            "inventory.stock_updated.v1" or "inventory.reserved.v1" or "inventory.released.v1"
                => ParseInventory(message),
            "order.completed.v1"
                => ParseOrderCompleted(message),
            _ => new ParsedReadModelEvent(Ignored: true)
        };
    }

    private ParsedReadModelEvent ParseIdentity(IncomingEvent message)
    {
        var header = identityParser.Header(message);
        if (header.IsFailure)
        {
            throw new InvalidDataException($"Invalid identity header for '{message.EventType}'.");
        }

        var body = identityParser.Body(header.Value, message.Body);
        if (body.IsFailure)
        {
            throw new InvalidDataException($"Invalid identity payload for '{message.EventType}'.");
        }

        if (body.Value.Role is null && !body.Value.IsActive.HasValue)
        {
            return new ParsedReadModelEvent(Ignored: true);
        }

        var ownerId = OwnerId.Create(body.Value.UserId);
        if (ownerId.IsFailure)
        {
            throw new InvalidDataException("Identity event contains invalid owner id.");
        }

        return new ParsedReadModelEvent(
            OwnerState: new OwnerStateProjection(
                ownerId.Value,
                body.Value.Role,
                body.Value.IsActive,
                header.Value.MessageId));
    }

    private static ParsedReadModelEvent ParseProductSnapshot(IncomingEvent message)
    {
        var dto = Deserialize(message.Body.Span, CatalogReadModelEventJsonContext.Default.ReadModelProductEventDto);
        if (dto.TenantId == Guid.Empty)
        {
            throw new InvalidDataException("Catalog event carries an empty tenant.");
        }

        var productId = ProductId.Create(dto.ProductId ?? dto.Id ?? Guid.Empty);
        var ownerId = OwnerId.Create(dto.UserId ?? Guid.Empty);
        var name = ProductName.Create(dto.Name ?? string.Empty);
        var category = ProductCategory.Create(dto.Category ?? string.Empty);
        var price = dto.Price.HasValue
            ? ProductPrice.Create(dto.Price.Value)
            : CSharpFunctionalExtensions.Result.Failure<ProductPrice, ProductsFlow.Kernel.Domain.Errors.DomainError>(
                ProductsFlow.Catalog.Domain.Errors.ProductErrors.InvalidPrice());
        var revision = SearchRevision.Create(dto.SearchRevision ?? 0);

        if (productId.IsFailure || ownerId.IsFailure || name.IsFailure || category.IsFailure || price.IsFailure ||
            revision.IsFailure)
        {
            throw new InvalidDataException($"Product event '{message.EventType}' violates domain invariants.");
        }

        var status = message.EventType switch
        {
            "product.activated.v2" => ProductStatus.Active,
            "product.deactivated.v2" => ProductStatus.Inactive,
            _ => (dto.IsActive ?? true) ? ProductStatus.Active : ProductStatus.Inactive
        };

        var createdAt = (dto.CreatedAtUtc ?? dto.CreatedAt ?? dto.OccurredAt ?? DateTimeOffset.UtcNow)
            .ToUniversalTime();
        var state = new ProductState(
            productId.Value,
            name.Value,
            dto.Description ?? string.Empty,
            price.Value,
            category.Value,
            ownerId.Value,
            status,
            revision.Value,
            createdAt) { TenantId = dto.TenantId };

        return new ParsedReadModelEvent(
            CatalogSnapshot: new ProjectProductCatalogSnapshotCommand(productId.Value, revision.Value, state));
    }

    private static ParsedReadModelEvent ParseProductTombstone(IncomingEvent message)
    {
        var dto = Deserialize(message.Body.Span, CatalogReadModelEventJsonContext.Default.ReadModelProductEventDto);
        if (dto.TenantId == Guid.Empty)
        {
            throw new InvalidDataException("Catalog event carries an empty tenant.");
        }

        var productId = ProductId.Create(dto.ProductId ?? dto.Id ?? Guid.Empty);
        var revision = SearchRevision.Create(dto.SearchRevision ?? 0);

        if (productId.IsFailure || revision.IsFailure)
        {
            throw new InvalidDataException("Product tombstone payload is invalid.");
        }

        return new ParsedReadModelEvent(
            CatalogSnapshot: new ProjectProductCatalogSnapshotCommand(productId.Value, revision.Value, Snapshot: null)
                { TenantId = dto.TenantId });
    }

    private static ParsedReadModelEvent ParseProductImage(IncomingEvent message)
    {
        var dto = Deserialize(message.Body.Span, CatalogReadModelEventJsonContext.Default.ReadModelProductEventDto);
        if (dto.TenantId == Guid.Empty)
        {
            throw new InvalidDataException("Catalog event carries an empty tenant.");
        }

        var productId = ProductId.Create(dto.ProductId ?? dto.Id ?? Guid.Empty);
        if (productId.IsFailure)
        {
            throw new InvalidDataException("Product image event contains invalid product id.");
        }

        if (string.Equals(message.EventType, "product.image_deleted.v2", StringComparison.Ordinal))
        {
            return new ParsedReadModelEvent(
                ImageMetadata: new ImageMetadataProjection(productId.Value, null, null) { TenantId = dto.TenantId });
        }

        var key = dto.ImageS3Key ?? dto.S3Key;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new InvalidDataException("Product image updated event requires an S3 key.");
        }

        var updatedAt = (dto.UpdatedAt ?? dto.OccurredAt ?? DateTimeOffset.UtcNow).ToUniversalTime();
        return new ParsedReadModelEvent(
            ImageMetadata: new ImageMetadataProjection(productId.Value, key, updatedAt) { TenantId = dto.TenantId });
    }

    private static ParsedReadModelEvent ParseInventory(IncomingEvent message)
    {
        var dto = Deserialize(message.Body.Span, CatalogReadModelEventJsonContext.Default.ReadModelInventoryEventDto);
        var productId = dto.ProductId ?? Guid.Empty;
        var available = dto.AvailableStock ?? dto.Available;
        var reserved = dto.ReservedStock ?? dto.Reserved ?? 0;
        var version = ResolveVersion(dto.Version ?? dto.OutboxId, message.MessageId);

        if (productId == Guid.Empty || !available.HasValue || available.Value < 0 || reserved < 0 || version <= 0)
        {
            throw new InvalidDataException($"Inventory event '{message.EventType}' payload is invalid.");
        }

        return new ParsedReadModelEvent(
            InventoryStock: new ProjectInventoryStockCommand(productId, available.Value, reserved, version));
    }

    private static ParsedReadModelEvent ParseOrderCompleted(IncomingEvent message)
    {
        var dto = Deserialize(message.Body.Span, CatalogReadModelEventJsonContext.Default.ReadModelOrderEventDto);
        var version = ResolveVersion(dto.OutboxId, message.MessageId)
            is var eventId and > 0
            ? eventId
            : dto.Version.GetValueOrDefault();
        var soldAt = (dto.CompletedAt ?? dto.OccurredAt ?? DateTimeOffset.UtcNow).ToUniversalTime();

        if (version <= 0)
        {
            throw new InvalidDataException("Order completed event requires a positive monotonic version.");
        }

        if (dto.Items is { Length: > 0 })
        {
            var quantities = new Dictionary<Guid, int>();
            foreach (var item in dto.Items)
            {
                var itemProductId = item.ProductId ?? Guid.Empty;
                var quantity = item.Quantity ?? 0;
                if (itemProductId == Guid.Empty || quantity <= 0)
                {
                    throw new InvalidDataException("Order completed item has invalid product_id or quantity.");
                }

                quantities[itemProductId] = checked(quantities.GetValueOrDefault(itemProductId) + quantity);
            }

            return new ParsedReadModelEvent(OrderSales: quantities
                .Select(item => new ProjectOrderSalesCommand(item.Key, item.Value, soldAt, version)).ToArray());
        }

        var productId = dto.ProductId ?? Guid.Empty;
        var singleQuantity = dto.Quantity ?? 0;
        if (productId == Guid.Empty || singleQuantity <= 0)
        {
            throw new InvalidDataException("Order completed event requires product_id and positive quantity.");
        }

        return new ParsedReadModelEvent(
            OrderSales: [new ProjectOrderSalesCommand(productId, singleQuantity, soldAt, version)]);
    }

    private static long ResolveVersion(long? payloadVersion, string? messageId)
    {
        if (payloadVersion is > 0)
        {
            return payloadVersion.Value;
        }

        return long.TryParse(messageId, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : 0;
    }

    private static T Deserialize<T>(
        ReadOnlySpan<byte> utf8Payload,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        try
        {
            return JsonSerializer.Deserialize(utf8Payload, typeInfo)
                   ?? throw new InvalidDataException("Event JSON deserialized to null.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Event JSON is malformed.", exception);
        }
    }
}
