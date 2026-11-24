using System.Text.Json;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Kernel.Platform.Pagination;
using IdentityDomain = ProductsFlow.Identity.Domain;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: Platform.
/// </summary>
public class PlatformTests
{
    /// <summary>
    /// Проверяет обратимость курсора и совместимость с исходным форматом Python.
    /// </summary>
    [Fact]
    public void CursorRoundTripsAndMatchesPythonEncoding()
    {
        var timestamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var id = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var token = Pagination.EncodeCursor(timestamp, id);
        Assert.Equal("MjAyNi0wMS0wMVQwMDowMDowMCswMDowMHwwMDAwMDAwMC0wMDAwLTAwMDAtMDAwMC0wMDAwMDAwMDAwMDE=", token);
        Assert.Equal(new Cursor(timestamp, id), Pagination.DecodeCursor(token));
        Assert.Throws<InvalidCursorException>(() => Pagination.DecodeCursor("not a cursor"));
    }

    /// <summary>
    /// Проверяет поля HTTP-ошибки и код ответа по доменной категории.
    /// </summary>
    [Fact]
    public void ErrorEnvelopeUsesSourceFieldsAndStatus()
    {
        var errors = DomainErrorList.Of([
            DomainError.Validation("a", "Bad a", "a"), DomainError.Validation("b", "Bad b", "b")
        ]);
        Assert.Equal(400, ApiErrors.StatusCode(errors.Type));
        var json = JsonSerializer.Serialize(ApiErrors.FromDomain(errors));
        Assert.Contains("\"details\"", json);
        Assert.Contains("\"field\":\"a\"", json);
        Assert.Equal("{\"data\":null,\"meta\":{}}", JsonSerializer.Serialize(new ApiResponse<object?>(null)));
    }

    /// <summary>
    /// Проверяет преобразование события и ограниченную экспоненциальную задержку.
    /// </summary>
    [Fact]
    public void OutboxMapsEventAndRetriesWithCappedBackoff()
    {
        var user = User.Register(Email.Create("user@example.test").Value, "hash");
        var row = Outbox.FromEvent(Assert.Single(user.PullEvents()));
        Assert.Equal("user.registered.v1", row.EventType);
        Assert.Equal(user.Id, row.AggregateId);
        Assert.Equal(TimeSpan.FromSeconds(1), Outbox.ComputeBackoff(1));
        Assert.Equal(TimeSpan.FromSeconds(300), Outbox.ComputeBackoff(int.MaxValue));
        Assert.Equal("legacy", Outbox.DeserializeTraceContext("legacy")["traceparent"]);
        Assert.Single(Outbox.DeserializeTraceContext("{\"traceparent\":\"x\",\"secret\":\"omit\"}"));
    }
}
