using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: EventContract.
/// </summary>
public class EventContractTests
{
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-11-22T00:00:00Z");

    /// <summary>
    /// Проверяет метаданные событий пользователя и однократную очистку их буфера.
    /// </summary>
    [Fact]
    public void IdentityEventsExposeWireMetadataAndAreDrainedOnce()
    {
        var user = User.Register(Email.Create("a@example.test").Value, "hash");
        IDomainEvent registered = Assert.Single(user.PullEvents());
        Assert.Equal("user.registered.v1", registered.EventType);
        Assert.Equal("User", registered.AggregateType);
        Assert.Equal(user.Id, registered.AggregateId);
        Assert.Equal("a@example.test", registered.ToPayload()["email"]);
        Assert.Empty(user.PullEvents());
        user.Delete();
        Assert.DoesNotContain("email", Assert.Single(user.PullEvents()).ToPayload().Keys);
    }

    /// <summary>
    /// Проверяет отсутствие данных каталога в событии удаления товара.
    /// </summary>
    [Fact]
    public void DeletedProductEventDoesNotExposeCatalogData()
    {
        var product = Product.Create(Guid.NewGuid(), "Phone", "private", 100m, "Phone", Guid.NewGuid(), BaseTime).Value;
        product.PullEvents();
        Assert.True(product.MarkDeleted(BaseTime.AddMinutes(1)).IsSuccess);
        IDomainEvent deleted = Assert.Single(product.PullEvents());
        Assert.Equal("product.deleted.v2", deleted.EventType);
        Assert.Equal(3, deleted.ToPayload().Count);
        Assert.DoesNotContain("description", deleted.ToPayload().Keys);
    }

    /// <summary>
    /// Проверяет совместимые строковые статусы в событиях обращений.
    /// </summary>
    [Fact]
    public void SupportStatusPayloadUsesOriginalUppercaseValues()
    {
        var ticket = Ticket.Create(Guid.NewGuid(), "subject", "message").Value;
        ticket.PullEvents();
        ticket.ChangeStatus(TicketStatus.InProgress, "admin");
        var payload = Assert.Single(ticket.PullEvents()).ToPayload();
        Assert.Equal("OPEN", payload["previous_status"]);
        Assert.Equal("IN_PROGRESS", payload["status"]);
    }
}
