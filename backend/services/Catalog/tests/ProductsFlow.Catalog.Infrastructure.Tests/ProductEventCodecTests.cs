using System.Text.Json.Nodes;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Infrastructure.EventSourcing;
using ProductsFlow.Catalog.Infrastructure.Transactions;
using ProductsFlow.Kernel.Platform.EventSourcing;

namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Проверяет версию внутренней схемы событий и безопасное восстановление без CLR-полиморфизма.
/// </summary>
public sealed class ProductEventCodecTests
{
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-11-22T00:00:00Z");

    /// <summary>
    /// Проверяет сохранение ID, времени, метаданных и состояния при сериализации и replay.
    /// </summary>
    [Fact]
    public void RoundTripKeepsIdentityAndDoesNotEmitChanges()
    {
        var codec = new ProductEventCodec(new CatalogOperationContext());
        var product = Product.Create(Guid.NewGuid(), "Product", "Description", 10m, "Books", Guid.NewGuid(), BaseTime)
            .Value;
        Assert.True(product.Update(BaseTime.AddMinutes(1), price: 12m).IsSuccess);

        var encoded = codec.Encode(product.Changes);
        Assert.Equal(product.Changes.Select(change => change.EventId), encoded.Select(change => change.EventId));
        Assert.Equal(product.Changes.Select(change => change.OccurredOnUtc),
            encoded.Select(change => change.OccurredAt));
        Assert.All(encoded, change =>
        {
            Assert.Null(change.ActorId);
            Assert.Null(change.TraceContext);
        });

        var stream = new EventStream(new EventStreamId(Product.AggregateTypeName, product.Id.Value), 2,
            encoded.Select((change, index) => new RecordedEvent(index + 1L, change)).ToArray());
        var restored = codec.Restore(stream);
        Assert.Equal(product.Snapshot(), restored.Snapshot());
        Assert.Equal(2, restored.ExpectedVersion);
        Assert.Empty(restored.Changes);
        Assert.Empty(restored.Events);
    }

    /// <summary>
    /// Проверяет отклонение неизвестной версии схемы и повреждённого JSON вместо частичного восстановления.
    /// </summary>
    /// <param name="data">Неподдерживаемые данные события.</param>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"schemaVersion\":2}")]
    [InlineData("{\"schemaVersion\":true}")]
    [InlineData("{\"schemaVersion\":1,\"state\":null}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("malformed")]
    public void RejectsUnknownOrInvalidSchema(string data)
    {
        var codec = new ProductEventCodec(new CatalogOperationContext());
        var stream = new EventStream(new EventStreamId(Product.AggregateTypeName, Guid.NewGuid()), 1,
        [
            new RecordedEvent(1, new PendingEvent(Guid.NewGuid(), "product.created.v2", data, BaseTime))
        ]);
        Assert.Throws<InvalidDataException>(() => codec.Restore(stream));
    }

    /// <summary>
    /// Проверяет последовательность версий независимо от гарантий реализации event store.
    /// </summary>
    [Fact]
    public void RejectsGapInRecordedVersions()
    {
        var codec = new ProductEventCodec(new CatalogOperationContext());
        var product = Product.Create(Guid.NewGuid(), "Product", "", 1m, "Books", Guid.NewGuid(), BaseTime).Value;
        var stream = new EventStream(new EventStreamId(Product.AggregateTypeName, product.Id.Value), 1,
            [new RecordedEvent(2, codec.Encode(product.Changes)[0])]);
        Assert.Throws<InvalidDataException>(() => codec.Restore(stream));
    }

    /// <summary>
    /// Проверяет обязательность полей состояния: отсутствие значения не подменяется значением CLR по умолчанию.
    /// </summary>
    /// <param name="field">Удаляемое поле внутренней схемы состояния.</param>
    [Theory]
    [InlineData("createdAt")]
    [InlineData("price")]
    [InlineData("description")]
    [InlineData("userId")]
    [InlineData("searchRevision")]
    [InlineData("isActive")]
    public void RejectsMissingStateFields(string field)
    {
        var codec = new ProductEventCodec(new CatalogOperationContext());
        var product = Product.Create(Guid.NewGuid(), "Product", "", 1m, "Books", Guid.NewGuid(), BaseTime).Value;
        var change = codec.Encode(product.Changes)[0];
        var data = JsonNode.Parse(change.Data)!;
        Assert.True(data["state"]!.AsObject().Remove(field));
        var stream = new EventStream(new EventStreamId(Product.AggregateTypeName, product.Id.Value), 1,
            [new RecordedEvent(1, change with { Data = data.ToJsonString() })]);
        Assert.Throws<InvalidDataException>(() => codec.Restore(stream));
    }
}
