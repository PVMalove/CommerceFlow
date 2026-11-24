using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Infrastructure;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверяет клиент Order на настоящем Catalog API, RSA-аутентификации и PostgreSQL-проекции владельца.
/// </summary>
public sealed class CatalogQuoteClientIntegrationTests
{
    /// <summary>
    /// Проверяет получение цены в копейках и запрет оформления после деактивации владельца товара.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки успешного и скрытого quote.</returns>
    [Fact]
    public async Task ReadsAuthoritativeCatalogPriceAndRejectsHiddenOwnerAsync()
    {
        await using var api = new CatalogApiTestHost();
        await api.StartAsync();
        var owner = Guid.NewGuid();
        var buyer = Guid.NewGuid();
        api.Users[owner] = ("user", true);
        await api.GrantAsync(owner);
        api.Users[buyer] = ("user", true);
        await api.GrantAsync(buyer);
        using var http = api.Client();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", api.Token(owner));
        using var created = await http.PostAsJsonAsync("/api/v1/products", new { name = "Checkout item", description = "Authoritative price", price = 12.345, category = "Books" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var product = body.RootElement.GetProperty("data").GetProperty("id").GetGuid();
        var registrations = new ServiceCollection();
        registrations.AddOrderCatalogClient(http.BaseAddress!)
            .ConfigureHttpClient(client => client.DefaultRequestHeaders.Add("X-Catalog-Tenant", api.TenantId.ToString("D")));
        await using var services = registrations.BuildServiceProvider();
        var catalog = services.GetRequiredService<ICheckoutQuoteProvider>();
        var quote = await catalog.GetUnitPriceKopecksAsync(product, 3, api.Token(buyer));
        Assert.True(quote.IsSuccess);
        Assert.Equal(1235, quote.Value);
        await api.ProjectOwnerAsync(owner, false);
        var hidden = await catalog.GetUnitPriceKopecksAsync(product, 3, api.Token(buyer));
        Assert.True(hidden.IsFailure);
        Assert.Equal(CheckoutErrors.CatalogUnavailable(), hidden.Error);
        var invalidToken = await catalog.GetUnitPriceKopecksAsync(product, 3, "invalid-token");
        Assert.True(invalidToken.IsFailure);
        Assert.Equal(CheckoutErrors.CatalogUnavailable(), invalidToken.Error);
    }
}
