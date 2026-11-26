using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Api;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.TestSupport.Containers;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверяет HTTP-контракты Catalog с настоящими JWT, JWKS, Identity и PostgreSQL.
/// </summary>
public class CatalogHttpApiIntegrationTests
{
    /// <summary>
    /// Проверяет создание, изменение, видимость, quote, удаление и аудит по HTTP без обхода прав ролью из JWT.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после полного жизненного цикла товара.</returns>
    [Fact]
    public async Task ProductLifecycleUsesRealAuthenticationAndAtomicApplicationHandlersAsync()
    {
        await using var host = new CatalogApiTestHost();
        await host.StartAsync();
        using var client = host.Client();
        var owner = Guid.NewGuid();
        var stranger = Guid.NewGuid();
        var admin = Guid.NewGuid();
        host.Users[owner] = ("user", true);
        await host.GrantAsync(owner);
        host.Users[stranger] = ("user", true);
        await host.GrantAsync(stranger);
        host.Users[admin] = ("admin", true);
        await host.GrantAsync(admin);
        var token = host.Token(owner);
        using var created = await SendAsync(client, HttpMethod.Post, "/api/v1/products", token,
            new { name = "Product", description = "Details", category = "Category", price = 1.005, user_id = stranger });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await BodyAsync(created);
        var id = body.GetProperty("data").GetProperty("id").GetGuid();
        Assert.Equal(owner, body.GetProperty("data").GetProperty("user_id").GetGuid());
        Assert.Empty(body.GetProperty("meta").EnumerateObject());
        using var list = await client.GetAsync("/api/v1/products");
        Assert.Single((await BodyAsync(list)).GetProperty("data").EnumerateArray());
        using var forbidden = await SendAsync(client, HttpMethod.Patch, $"/api/v1/products/{id}", host.Token(stranger), new { price = 99 });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal("PRODUCT_ACCESS_DENIED", (await BodyAsync(forbidden)).GetProperty("error").GetProperty("code").GetString());
        using var updated = await SendAsync(client, HttpMethod.Patch, $"/api/v1/products/{id}", token, new { price = 2.675 });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        using var quote = await SendAsync(client, HttpMethod.Get, $"/api/v1/products/{id}/quote?quantity=3", token);
        var quoted = (await BodyAsync(quote)).GetProperty("data");
        Assert.Equal(268, quoted.GetProperty("unit_price_kopecks").GetInt64());
        Assert.Equal(3, quoted.GetProperty("quantity").GetInt32());
        using var deactivated = await SendAsync(client, HttpMethod.Patch, $"/api/v1/products/{id}/deactivate", token);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        using var hidden = await client.GetAsync($"/api/v1/products/{id}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var ownerView = await SendAsync(client, HttpMethod.Get, $"/api/v1/products/{id}", token);
        Assert.Equal(HttpStatusCode.OK, ownerView.StatusCode);
        using var adminView = await SendAsync(client, HttpMethod.Get, $"/api/v1/products/{id}", host.Token(admin));
        Assert.Equal(HttpStatusCode.OK, adminView.StatusCode);
        using var inactiveQuote = await SendAsync(client, HttpMethod.Get, $"/api/v1/products/{id}/quote?quantity=1", host.Token(admin));
        Assert.Equal(HttpStatusCode.Conflict, inactiveQuote.StatusCode);
        using var reactivated = await SendAsync(client, HttpMethod.Patch, $"/api/v1/products/{id}/activate", token);
        Assert.Equal(HttpStatusCode.OK, reactivated.StatusCode);
        await host.ProjectOwnerAsync(owner, false);
        using var ownerHiddenQuote = await SendAsync(client, HttpMethod.Get, $"/api/v1/products/{id}/quote?quantity=1", token);
        Assert.Equal("CHECKOUT_QUOTE_PRODUCT_HIDDEN", (await BodyAsync(ownerHiddenQuote)).GetProperty("error").GetProperty("code").GetString());
        host.IdentityUnavailable = true;
        using var identityFailure = await SendAsync(client, HttpMethod.Get, $"/api/v1/products/{id}", host.Token(admin));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, identityFailure.StatusCode);
        Assert.Equal("IDENTITY_UNAVAILABLE", (await BodyAsync(identityFailure)).GetProperty("error").GetProperty("code").GetString());
        using var blocked = await SendAsync(client, HttpMethod.Delete, $"/api/v1/products/{id}", token);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        host.IdentityUnavailable = false;
        using var deleted = await SendAsync(client, HttpMethod.Delete, $"/api/v1/products/{id}", host.Token(admin));
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await BodyAsync(deleted)).GetProperty("data").ValueKind);
        using var ownerAudit = await SendAsync(client, HttpMethod.Get, $"/api/v1/products/{id}/audit", token);
        Assert.Equal(HttpStatusCode.Forbidden, ownerAudit.StatusCode);
        using var adminAudit = await SendAsync(client, HttpMethod.Get, $"/api/v1/products/{id}/audit", host.Token(admin));
        Assert.Equal(5, (await BodyAsync(adminAudit)).GetProperty("data").GetArrayLength());
        using var firstAuditPage = await SendAsync(client, HttpMethod.Get,
            $"/api/v1/products/{id}/audit?limit=2", host.Token(admin));
        var firstEntries = (await BodyAsync(firstAuditPage)).GetProperty("data");
        Assert.Equal(2, firstEntries.GetArrayLength());
        var anchor = firstEntries[1].GetProperty("id").GetInt64();
        using var secondAuditPage = await SendAsync(client, HttpMethod.Get,
            $"/api/v1/products/{id}/audit?limit=2&before_id={anchor}", host.Token(admin));
        var secondEntries = (await BodyAsync(secondAuditPage)).GetProperty("data");
        Assert.Equal(2, secondEntries.GetArrayLength());
        Assert.True(secondEntries[0].GetProperty("id").GetInt64() < anchor);
        Assert.Equal(1, host.JwksCalls);
    }

    /// <summary>
    /// Проверяет обязательную и необязательную аутентификацию и безопасные конверты ошибок входных данных.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки отказов HTTP.</returns>
    [Fact]
    public async Task InvalidTokensNeverFallBackToAnonymousAndRequestErrorsStayStructuredAsync()
    {
        await using var host = new CatalogApiTestHost();
        await host.StartAsync();
        using var client = host.Client();
        var owner = Guid.NewGuid();
        host.Users[owner] = ("user", true);
        await host.GrantAsync(owner);
        var token = host.Token(owner);
        var path = $"/api/v1/products/{Guid.NewGuid()}";
        using var anonymous = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, anonymous.StatusCode);
        foreach (var invalid in new[] { "malformed-token", host.Token(owner, expired: true), host.Token(owner, issuer: "attacker"), host.Token(owner, audience: "other") })
        {
            using var denied = await SendAsync(client, HttpMethod.Get, path, invalid);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            Assert.Equal("UNAUTHORIZED", (await BodyAsync(denied)).GetProperty("error").GetProperty("code").GetString());
        }
        using var missingAuth = await SendAsync(client, HttpMethod.Post, "/api/v1/products", null, new { name = "Product", category = "Category", price = 1 });
        Assert.Equal(HttpStatusCode.Unauthorized, missingAuth.StatusCode);
        using var invalidShape = await SendAsync(client, HttpMethod.Post, "/api/v1/products", token, new { category = "Category" });
        Assert.Equal(HttpStatusCode.BadRequest, invalidShape.StatusCode);
        Assert.Equal("general_multiple_validation_errors", (await BodyAsync(invalidShape)).GetProperty("error").GetProperty("code").GetString());
        using var malformedRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/products") { Content = new StringContent("{", Encoding.UTF8, "application/json") };
        malformedRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var malformed = await client.SendAsync(malformedRequest);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, malformed.StatusCode);
        using var invalidDomain = await SendAsync(client, HttpMethod.Post, "/api/v1/products", token, new { name = "Product", category = "Category", price = -1 });
        Assert.Equal(HttpStatusCode.BadRequest, invalidDomain.StatusCode);
        Assert.Equal("invalid_price", (await BodyAsync(invalidDomain)).GetProperty("error").GetProperty("code").GetString());
        foreach (var query in new[] { "limit=0", "sort=bogus", "min_price=NaN" })
        {
            using var invalidList = await client.GetAsync("/api/v1/products?" + query);
            Assert.Equal(HttpStatusCode.BadRequest, invalidList.StatusCode);
        }
        using var conflict = await client.GetAsync("/api/v1/products?after=x&before=y");
        Assert.Equal(HttpStatusCode.BadRequest, conflict.StatusCode);
        Assert.Equal("PRODUCT_LIST_CURSOR_CONFLICT", (await BodyAsync(conflict)).GetProperty("error").GetProperty("code").GetString());
        using var missingQuantity = await SendAsync(client, HttpMethod.Get, path + "/quote", token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missingQuantity.StatusCode);
        Assert.Equal("quantity", (await BodyAsync(missingQuantity)).GetProperty("error").GetProperty("details")[0].GetProperty("field").GetString());
        using var zeroQuantity = await SendAsync(client, HttpMethod.Get, path + "/quote?quantity=0", token);
        Assert.Equal("invalid_quantity", (await BodyAsync(zeroQuantity)).GetProperty("error").GetProperty("code").GetString());
        using var wrongMethod = await SendAsync(client, HttpMethod.Put, path, token);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, wrongMethod.StatusCode);
        Assert.Equal("METHOD_NOT_ALLOWED", (await BodyAsync(wrongMethod)).GetProperty("error").GetProperty("code").GetString());
    }

    /// <summary>
    /// Проверяет реальные query-параметры и курсоры при переходах вперёд и назад по витрине.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после чтения всех страниц.</returns>
    [Fact]
    public async Task ListingPreservesPythonEnvelopeFiltersAndBidirectionalCursorsAsync()
    {
        await using var host = new CatalogApiTestHost();
        await host.StartAsync();
        using var client = host.Client();
        var owner = Guid.NewGuid();
        host.Users[owner] = ("user", true);
        await host.GrantAsync(owner);
        var token = host.Token(owner);
        for (var index = 0; index < 7; index++)
        {
            using var created = await SendAsync(client, HttpMethod.Post, "/api/v1/products", token,
                new { name = $"Product {index}", category = "Category", price = index / 2 });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }
        using var firstResponse = await client.GetAsync("/api/v1/products?limit=2&sort=price_asc");
        var first = await BodyAsync(firstResponse);
        var ids = first.GetProperty("data").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
        var next = first.GetProperty("meta").GetProperty("next_cursor").GetString();
        using var secondResponse = await client.GetAsync("/api/v1/products?limit=2&sort=price_asc&after=" + Uri.EscapeDataString(next!));
        var second = await BodyAsync(secondResponse);
        var previous = second.GetProperty("meta").GetProperty("prev_cursor").GetString();
        using var backResponse = await client.GetAsync("/api/v1/products?limit=2&sort=price_asc&before=" + Uri.EscapeDataString(previous!));
        Assert.Equal(ids, (await BodyAsync(backResponse)).GetProperty("data").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList());
        while (next is not null)
        {
            using var response = await client.GetAsync("/api/v1/products?limit=2&sort=price_asc&after=" + Uri.EscapeDataString(next));
            var page = await BodyAsync(response);
            ids.AddRange(page.GetProperty("data").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()));
            next = page.GetProperty("meta").GetProperty("next_cursor").GetString();
        }
        Assert.Equal(7, ids.Count);
        Assert.Equal(7, ids.Distinct().Count());
        using var filtered = await client.GetAsync("/api/v1/products?category=Category&min_price=1&max_price=2");
        Assert.Equal(4, (await BodyAsync(filtered)).GetProperty("data").GetArrayLength());
        using var wrongSort = await client.GetAsync("/api/v1/products?sort=newest&after=" + Uri.EscapeDataString(previous!));
        Assert.Equal("PRODUCT_LIST_INVALID_CURSOR", (await BodyAsync(wrongSort)).GetProperty("error").GetProperty("code").GetString());
    }

    /// <summary>
    /// Проверяет настоящий CLI миграции новой базы без конфигурации Identity и без запуска HTTP-хоста.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после запуска процесса и проверки схемы EF Core.</returns>
    [Fact]
    public async Task MigrationCommandAppliesSchemaAndExitsWithoutIdentityAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        var testAssembly = typeof(CatalogHttpApiIntegrationTests).Assembly.Location;
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add("--runtimeconfig");
        start.ArgumentList.Add(Path.ChangeExtension(testAssembly, ".runtimeconfig.json"));
        start.ArgumentList.Add("--depsfile");
        start.ArgumentList.Add(Path.ChangeExtension(testAssembly, ".deps.json"));
        start.ArgumentList.Add(typeof(ProductsFlow.Catalog.Host.Migrator.Inject).Assembly.Location);
        start.ArgumentList.Add("--migrate");
        start.Environment["CatalogMigrator__PersistenceProvider"] = "PostgresLegacy";
        start.Environment["ConnectionStrings__Catalog"] = postgres.GetConnectionString();
        start.Environment.Remove("Identity__BaseAddress");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(deadline.Token);
        Assert.True(process.ExitCode == 0, await errors + await output);
        await using var context = new CatalogDbContext(new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql(postgres.GetConnectionString()).Options);
        Assert.Contains(await context.Database.GetAppliedMigrationsAsync(), name => name.EndsWith("InitialCatalog", StringComparison.Ordinal));
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null) { request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token); }
        if (body is not null) { request.Content = JsonContent.Create(body); }
        return await client.SendAsync(request);
    }

    private async Task<JsonElement> BodyAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();
}
