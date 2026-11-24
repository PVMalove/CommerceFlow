using ProductsFlow.Kernel.Domain;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Domain.ValueObjects;
using SupportDomain = ProductsFlow.Support.Domain;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: SupportResult.
/// </summary>
public class SupportResultTests
{
    /// <summary>
    /// Проверяет одновременный возврат ошибок темы и первого сообщения.
    /// </summary>
    [Fact]
    public void CreateReportsBothValidationFailures()
    {
        var result = Ticket.Create(Guid.NewGuid(), "   ", "  ");
        Assert.True(result.IsFailure);
        var errors = Assert.IsType<DomainErrorList>(result.Error);
        Assert.Equal(new[] { "invalid_subject", "invalid_first_message" }, errors.Errors.Select(e => e.Code));
    }

    /// <summary>
    /// Проверяет отсутствие изменений и событий при недопустимых операциях над сообщениями.
    /// </summary>
    [Fact]
    public void FailedMessageMutationsNeverChangeStateOrEmitEvents()
    {
        var author = Guid.NewGuid();
        var ticket = Ticket.Create(author, "subject", "first").Value;
        var message = Assert.Single(ticket.Messages);
        ticket.PullEvents();
        Assert.Equal("message_not_found", ticket.EditMessage(message.Id, Guid.NewGuid(), "changed", "user").Error.Code);
        Assert.Equal("invalid_body", ticket.EditMessage(message.Id, author, " ", "user").Error.Code);
        Assert.Equal("first", message.Body);
        Assert.Empty(ticket.Events);
        Assert.True(ticket.DeleteMessage(message.Id, author, "user").IsSuccess);
        ticket.PullEvents();
        Assert.Equal("message_already_deleted", ticket.EditMessage(message.Id, author, "changed", "user").Error.Code);
        Assert.Empty(ticket.Events);
    }

    /// <summary>
    /// Проверяет защиту системных сообщений и удаление администратором в закрытом обращении.
    /// </summary>
    [Fact]
    public void SystemMessagesCannotBeEditedAndClosedTicketAllowsAdminDeletion()
    {
        var author = Guid.NewGuid();
        var ticket = Ticket.Create(author, "subject", "first").Value;
        var system = ticket.AddMessage(author, "system", "system", isSystem: true).Value;
        Assert.Equal("message_immutable", ticket.DeleteMessage(system.Id, author, "admin").Error.Code);
        Assert.True(ticket.ChangeStatus(TicketStatus.InProgress, "admin").IsSuccess);
        Assert.True(ticket.ChangeStatus(TicketStatus.Resolved, "admin").IsSuccess);
        Assert.True(ticket.ChangeStatus(TicketStatus.Closed, "admin").IsSuccess);
        var first = ticket.Messages[0];
        Assert.Equal("ticket_closed", ticket.DeleteMessage(first.Id, author, "user").Error.Code);
        Assert.True(ticket.DeleteMessage(first.Id, Guid.NewGuid(), "admin").IsSuccess);
    }
}
