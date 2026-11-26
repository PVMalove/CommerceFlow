using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.DomainEvents;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверяет восстановление товара из истории, версии, переполнение ревизии и отделение новых событий от повторного применения.
/// </summary>
public sealed class ProductEventSourcingTests
{
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-11-22T00:00:00Z");

    /// <summary>
    /// Проверяет полный жизненный цикл и повторное применение без новых событий.
    /// </summary>
    [Fact]
    public void ReplaysLifecycleWithoutEmittingEvents()
    {
        var product = Product.Create(Guid.NewGuid(), "Initial", "Description", 10m, "Books", Guid.NewGuid(), BaseTime)
            .Value;
        Assert.True(product.Update(BaseTime.AddMinutes(1), name: "Updated", price: 20m).IsSuccess);
        Assert.True(product.Deactivate(BaseTime.AddMinutes(2)).IsSuccess);
        Assert.True(product.Activate(BaseTime.AddMinutes(3)).IsSuccess);
        Assert.True(product.MarkDeleted(BaseTime.AddMinutes(4)).IsSuccess);

        var history = product.Changes.ToArray();
        var restored = Product.FromHistory(history);

        Assert.Equal(product.Snapshot(), restored.Snapshot());
        Assert.True(restored.IsDeleted);
        Assert.Equal(ProductStatus.Deleted, restored.Status);
        Assert.Equal(5, restored.Version);
        Assert.Equal(5, restored.ExpectedVersion);
        Assert.Empty(restored.Changes);
        Assert.Empty(restored.Events);
        Assert.Equal(BaseTime, restored.CreatedAtUtc);
        Assert.Equal(5, restored.SearchRevision.Value);
        Assert.Equal(ProductEventType.Deleted.Name, history[^1].EventType);
        Assert.IsType<ProductDeletedEvent>(history[^1]);
        Assert.Null(history[^1].Snapshot);

        Assert.True(restored.Update(BaseTime.AddMinutes(5), name: "Resurrected").IsFailure);
        Assert.True(restored.Activate(BaseTime.AddMinutes(6)).IsFailure);
        Assert.True(restored.MarkDeleted(BaseTime.AddMinutes(7)).IsSuccess);
        Assert.Equal(5, restored.Version);
        Assert.Empty(restored.Changes);
    }

    /// <summary>
    /// Проверяет сохранность pending-истории при выдаче интеграционных событий и явное подтверждение версии.
    /// </summary>
    [Fact]
    public void DrainingIntegrationEventsDoesNotDiscardHistory()
    {
        var product = Product.Create(Guid.NewGuid(), "Initial", "", 1m, "Books", Guid.NewGuid(), BaseTime).Value;
        Assert.Equal(1, product.Version);
        Assert.Equal(0, product.ExpectedVersion);

        var first = Assert.Single(product.PullEvents());
        Assert.Empty(product.Events);
        Assert.Equal(first.EventId, Assert.Single(product.Changes).EventId);

        Assert.True(product.Update(BaseTime.AddMinutes(1), price: 2m).IsSuccess);
        var history = product.Changes.ToArray();

        Assert.Throws<InvalidOperationException>(() => product.AcceptChanges(1));
        Assert.Equal(2, product.Changes.Count);

        product.AcceptChanges(2);
        Assert.Equal(2, product.ExpectedVersion);
        Assert.Empty(product.Changes);
        Assert.Empty(product.Events);
        Assert.Equal(product.Snapshot(), Product.FromHistory(history).Snapshot());
    }

    /// <summary>
    /// Проверяет независимость сохранённой поисковой ревизии от номера события после импорта.
    /// </summary>
    [Fact]
    public void ImportedBaselineKeepsSearchRevisionIndependentOfStreamVersion()
    {
        var original = Product.Create(Guid.NewGuid(), "Imported", "", 1m, "Books", Guid.NewGuid(), BaseTime).Value;
        var revision17 = SearchRevision.Create(17).Value;
        var state = original.Snapshot() with { SearchRevision = revision17 };
        var baseline = new ProductImportedEvent(
            Guid.NewGuid(),
            state.Id,
            state.OwnerId,
            revision17,
            state,
            BaseTime);

        var imported = Product.FromHistory([baseline]);
        Assert.Equal(1, imported.Version);
        Assert.Equal(1, imported.ExpectedVersion);
        Assert.Equal(17, imported.SearchRevision.Value);

        Assert.True(imported.Update(BaseTime.AddMinutes(1), name: "Changed").IsSuccess);
        Assert.Equal(2, imported.Version);
        Assert.Equal(1, imported.ExpectedVersion);
        Assert.Equal(18, imported.SearchRevision.Value);
        Assert.Equal(imported.Snapshot(), Product.FromHistory([baseline, .. imported.Changes]).Snapshot());
    }

    /// <summary>
    /// Проверяет отклонение неверного начала потока, дубликата создания, пропуска ревизии, подмены владельца и мутаций после удаления.
    /// </summary>
    /// <param name="corruption">Вид нарушения истории.</param>
    [Theory]
    [InlineData("empty")]
    [InlineData("missing-create")]
    [InlineData("duplicate-create")]
    [InlineData("revision-gap")]
    [InlineData("owner")]
    [InlineData("deleted-first")]
    [InlineData("after-deletion")]
    [InlineData("created-inactive")]
    public void RejectsCorruptHistory(string corruption)
    {
        var product = Product.Create(Guid.NewGuid(), "Initial", "", 1m, "Books", Guid.NewGuid(), BaseTime).Value;
        var first = Assert.IsType<ProductCreatedEvent>(product.Changes[0]);

        product.Update(BaseTime.AddMinutes(1), price: 2m);
        var second = Assert.IsType<ProductUpdatedEvent>(product.Changes[1]);

        product.MarkDeleted(BaseTime.AddMinutes(2));
        var deletion = Assert.IsType<ProductDeletedEvent>(product.Changes[2]);

        var revision3 = SearchRevision.Create(3).Value;

        ProductDomainEvent[] history = corruption switch
        {
            "empty" => [],
            "missing-create" => [second],
            "duplicate-create" => [first, first],
            "revision-gap" =>
            [
                first,
                second with
                {
                    EventId = Guid.NewGuid(),
                    SearchRevision = revision3,
                    State = second.State with { SearchRevision = revision3 }
                }
            ],
            "owner" =>
                [first, second with { EventId = Guid.NewGuid(), OwnerId = OwnerId.Create(Guid.NewGuid()).Value }],
            "deleted-first" => [deletion],
            "after-deletion" => [first, second, deletion, second with { EventId = Guid.NewGuid() }],
            "created-inactive" => [first with { State = first.State with { Status = ProductStatus.Inactive } }],
            _ => throw new ArgumentOutOfRangeException(nameof(corruption))
        };

        Assert.Throws<InvalidDataException>(() => Product.FromHistory(history));
    }

    /// <summary>
    /// Проверяет возврат доменной ошибки <c>search_revision_overflow</c> и неизменность состояния при переполнении поисковой ревизии.
    /// </summary>
    /// <param name="operation">Операция изменения товара.</param>
    [Theory]
    [InlineData("update")]
    [InlineData("deactivate")]
    [InlineData("delete")]
    public void RevisionOverflowReturnsFailureWithoutMutatingAggregate(string operation)
    {
        var original = Product.Create(Guid.NewGuid(), "Initial", "", 1m, "Books", Guid.NewGuid(), BaseTime).Value;
        var maxRevision = SearchRevision.Create(int.MaxValue).Value;
        var state = original.Snapshot() with { SearchRevision = maxRevision };
        var product = Product.FromHistory(
        [
            new ProductImportedEvent(Guid.NewGuid(), state.Id, state.OwnerId, maxRevision, state, BaseTime)
        ]);

        var nextTime = BaseTime.AddMinutes(1);
        var result = operation switch
        {
            "update" => product.Update(nextTime, name: "Changed"),
            "deactivate" => product.Deactivate(nextTime),
            "delete" => product.MarkDeleted(nextTime),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        Assert.True(result.IsFailure);
        Assert.Equal("search_revision_overflow", result.Error.Code);
        Assert.Equal(state, product.Snapshot());
        Assert.False(product.IsDeleted);
        Assert.Equal(1, product.Version);
        Assert.Empty(product.Changes);
    }

    /// <summary>
    /// Проверяет отказ значений цены с плавающей запятой, которые нельзя представить в точном денежном типе.
    /// </summary>
    /// <param name="price">Неограниченное или неопределённое значение double.</param>
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void RejectsNonFinitePrices(double price)
    {
        var result = ProductPrice.FromDouble(price);
        Assert.True(result.IsFailure);
        Assert.Equal("invalid_price", result.Error.Code);
    }
}
