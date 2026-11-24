using System.Text;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.Application.OwnerProjection;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Проверяет совместимый контракт Identity и безопасную семантику частичных событий.
/// </summary>
public sealed class IdentityEventParserTests : IDisposable
{
    private readonly ServiceProvider services =
        new ServiceCollection().AddCatalogOwnerProjection().BuildServiceProvider();

    /// <summary>
    /// Проверяет значения активности и роли, задаваемые типом события.
    /// </summary>
    /// <param name="type">Тип события Identity.</param>
    /// <param name="role">Ожидаемая роль либо <c>null</c>.</param>
    /// <param name="active">Ожидаемая активность либо <c>null</c>.</param>
    [Theory]
    [InlineData("user.registered.v1", "user", true)]
    [InlineData("user.activated.v1", null, true)]
    [InlineData("user.deactivated.v1", null, false)]
    [InlineData("user.deleted.v1", null, false)]
    [InlineData("user.password_changed.v1", null, null)]
    public void AppliesEventSpecificDefaults(string type, string? role, bool? active)
    {
        var parser = this.services.GetRequiredService<IdentityEventParser>();
        var id = Guid.NewGuid();
        var message = Message(type, "42", $"{{\"user_id\":\"{id}\"}}");
        var change = parser.Body(parser.Header(message).Value, message.Body).Value;
        Assert.Equal(id, change.UserId);
        Assert.Equal(role, change.Role);
        Assert.Equal(active, change.IsActive);
    }

    /// <summary>
    /// Проверяет совместимые имена id/new_role и сохранение отсутствующего поля активности.
    /// </summary>
    [Fact]
    public void ReadsLegacyFieldNamesWithoutInventingActivity()
    {
        var parser = this.services.GetRequiredService<IdentityEventParser>();
        var id = Guid.NewGuid();
        var message = Message("user.role_changed.v1", "42", $"{{\"id\":\"{id}\",\"new_role\":\"admin\"}}");
        var change = parser.Body(parser.Header(message).Value, message.Body).Value;
        Assert.Equal(id, change.UserId);
        Assert.Equal("admin", change.Role);
        Assert.Null(change.IsActive);
    }

    /// <summary>
    /// Проверяет отказ при неизвестном типе или неположительном номере outbox.
    /// </summary>
    /// <param name="type">Тип AMQP.</param>
    /// <param name="id">Номер outbox в заголовке.</param>
    [Theory]
    [InlineData("other.event.v1", "1")]
    [InlineData("user.activated.v1", null)]
    [InlineData("user.activated.v1", "0")]
    [InlineData("user.activated.v1", "-1")]
    [InlineData("user.activated.v1", "not-a-number")]
    [InlineData("user.activated.v1", "9223372036854775808")]
    public void RejectsInvalidHeaders(string type, string? id)
    {
        Assert.Equal("INVALID_IDENTITY_EVENT",
            this.services.GetRequiredService<IdentityEventParser>().Header(Message(type, id, "{}")).Error.Code);
    }

    /// <summary>
    /// Проверяет повреждённые тела, UUID и некорректные типы частичных полей.
    /// </summary>
    /// <param name="body">Некорректное тело пользовательского события.</param>
    [Theory]
    [InlineData("not-json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"user_id\":\"invalid\"}")]
    [InlineData("{\"user_id\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{\"user_id\":\"11111111-1111-1111-1111-111111111111\",\"role\":false}")]
    [InlineData("{\"user_id\":\"11111111-1111-1111-1111-111111111111\",\"role\":\" \"}")]
    [InlineData("{\"user_id\":\"11111111-1111-1111-1111-111111111111\",\"is_active\":\"true\"}")]
    public void RejectsMalformedPayloads(string body)
    {
        var parser = this.services.GetRequiredService<IdentityEventParser>();
        var message = Message("user.registered.v1", "1", body);
        var error = parser.Body(parser.Header(message).Value, message.Body).Error;
        Assert.Equal("INVALID_IDENTITY_EVENT", error.Code);
        Assert.DoesNotContain(body, error.Description);
    }

    /// <summary>
    /// Проверяет обязательную роль role_changed и приоритет типа события над переданной активностью.
    /// </summary>
    [Fact]
    public void RequiresRoleAndCannotActivateThroughDeactivationPayload()
    {
        var parser = this.services.GetRequiredService<IdentityEventParser>();
        var body = Encoding.UTF8.GetBytes($"{{\"user_id\":\"{Guid.NewGuid()}\",\"is_active\":true}}");
        Assert.True(parser.Body(new(1, "user.role_changed.v1"), body).IsFailure);
        Assert.False(parser.Body(new(1, "user.deactivated.v1"), body).Value.IsActive);
        Assert.False(parser.Body(new(1, "user.deleted.v1"), body).Value.IsActive);
        Assert.True(parser.Body(new(1, "user.registered.v1"), new byte[64 * 1024 + 1]).IsFailure);
        var password = parser.Body(new(1, "user.password_changed.v1"), body).Value;
        Assert.Null(password.Role);
        Assert.Null(password.IsActive);
    }

    /// <summary>
    /// Освобождает контейнер теста.
    /// </summary>
    public void Dispose() => this.services.Dispose();

    private IncomingEvent Message(string type, string? id, string body) => new(Encoding.UTF8.GetBytes(body), id, type,
        type, new Dictionary<string, string>());
}
