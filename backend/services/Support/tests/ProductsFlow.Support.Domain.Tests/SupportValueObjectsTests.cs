using ProductsFlow.Support.Domain.Enums;
using ProductsFlow.Support.Domain.Errors;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Domain.Tests;

/// <summary>
/// Unit-тесты объектов-значений и Smart Enum домена <c>ProductsFlow.Support.Domain</c>.
/// </summary>
public sealed class SupportValueObjectsTests
{
    /// <summary>
    /// Проверяет валидацию и сортировку <see cref="TicketId"/> и <see cref="TicketMessageId"/>.
    /// </summary>
    [Fact]
    public void TypedIdsRejectEmptyGuidAndFormatAsStandardD()
    {
        Assert.Equal("invalid_ticket_id", TicketId.Create(Guid.Empty).Error.Code);
        Assert.Equal("invalid_message_id", TicketMessageId.Create(Guid.Empty).Error.Code);

        var guid = Guid.NewGuid();
        var ticketId = TicketId.Create(guid).Value;
        var messageId = TicketMessageId.Create(guid).Value;

        Assert.Equal(guid.ToString("D"), ticketId.ToString());
        Assert.Equal(guid.ToString("D"), messageId.ToString());
        Assert.Equal(0, ticketId.CompareTo(TicketId.Create(guid).Value));
        Assert.Equal(0, messageId.CompareTo(TicketMessageId.Create(guid).Value));
    }

    /// <summary>
    /// Проверяет границы длины и null-безопасность <see cref="TicketSubject"/> и <see cref="TicketMessageBody"/>.
    /// </summary>
    [Fact]
    public void SubjectAndMessageBodyTrimAndValidateBounds()
    {
        Assert.Equal("invalid_subject", TicketSubject.Create(null).Error.Code);
        Assert.Equal("invalid_subject", TicketSubject.Create("   ").Error.Code);
        Assert.Equal("invalid_subject", TicketSubject.Create(new string('X', TicketSubject.MaxLength + 1)).Error.Code);
        Assert.Equal("Тема", TicketSubject.Create("  Тема  ").Value.Value);

        Assert.Equal("invalid_body", TicketMessageBody.Create(null, SupportErrors.InvalidBody()).Error.Code);
        Assert.Equal("invalid_body", TicketMessageBody.Create(new string('Y', TicketMessageBody.MaxLength + 1), SupportErrors.InvalidBody()).Error.Code);
        Assert.Equal("Текст", TicketMessageBody.Create("  Текст  ", SupportErrors.InvalidBody()).Value.Value);
    }

    /// <summary>
    /// Проверяет полноту Smart Enum <see cref="SupportEventType"/> и валидацию <see cref="SupportActorCategory"/>.
    /// </summary>
    [Fact]
    public void EventTypesAndActorCategoriesMatchWireContracts()
    {
        Assert.Equal(5, SupportEventType.All.Count);
        foreach (var eventType in SupportEventType.All)
        {
            Assert.Same(eventType, SupportEventType.FromName(eventType.Name));
            Assert.Equal("Ticket", eventType.AggregateType);
        }

        Assert.Null(SupportEventType.FromName("ticket.unknown.v1"));
        Assert.True(SupportActorCategory.IsValid(SupportActorCategory.User));
        Assert.True(SupportActorCategory.IsValid(SupportActorCategory.Admin));
        Assert.True(SupportActorCategory.IsValid(SupportActorCategory.System));
        Assert.False(SupportActorCategory.IsValid("guest"));
        Assert.False(SupportActorCategory.IsValid(null));
    }
}
