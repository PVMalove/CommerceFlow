using Grpc.Core;
using Grpc.Net.Client;
using ProductsFlow.Catalog.Contracts.Grpc;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Persistence.Postgres.Outbox;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>Проверяет tenant-границу и конкурентный барьер записи на настоящей PostgreSQL.</summary>
public sealed class CatalogTenantIntegrationTests
{
    /// <summary>Один администратор в двух tenant видит только ресурсы выбранного tenant.</summary>
    [Fact]
    public async Task IsolatesOtherTenantsAcrossPooledRequestsAsync()
    {
        await using var host = new CatalogApiTestHost();
        await host.StartAsync();
        var actor = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        host.Users[actor] = ("admin", true);
        await host.GrantAsync(actor);
        await host.GrantAsync(actor, tenantB);
        using var clientA = host.Client();
        using var clientB = host.Client(tenantB);
        using var nonMember = host.Client(Guid.NewGuid());
        var token = new AuthenticationHeaderValue("Bearer", host.Token(actor));
        clientA.DefaultRequestHeaders.Authorization = token;
        clientB.DefaultRequestHeaders.Authorization = token;
        nonMember.DefaultRequestHeaders.Authorization = token;

        var productA = await CreateAsync(clientA, "Tenant A item");
        var productB = await CreateAsync(clientB, "Tenant B item");
        for (var iteration = 0; iteration < 3; iteration++)
        {
            var prefix = $"/api/v1/products/{productA}";
            using var foreignProduct = await clientB.GetAsync(prefix);
            using var foreignAudit = await clientB.GetAsync(prefix + "/audit");
            using var foreignUpdate = await clientB.PatchAsJsonAsync(prefix, new { price = 99 });
            Assert.Equal(HttpStatusCode.NotFound, foreignProduct.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, foreignAudit.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, foreignUpdate.StatusCode);
            Assert.Equal(productA, await ReadOneListedProductAsync(clientA));
            Assert.Equal(productB, await ReadOneListedProductAsync(clientB));
        }

        using var forbidden = await nonMember.GetAsync("/api/v1/products");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        clientA.DefaultRequestHeaders.Remove("X-Catalog-Tenant");
        using var missing = await clientA.GetAsync("/api/v1/products");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        await using var source = NpgsqlDataSource.Create(host.ConnectionString);
        await using var outbox = await new PostgresOutboxFactory(source).BeginAsync(CancellationToken.None);
        var messages = await outbox.ClaimUnpublishedAsync(10, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Contains(messages, row => row.AggregateId == productA
            && row.Payload["tenant_id"]?.ToString() == host.TenantId.ToString("D"));
        Assert.Contains(messages, row => row.AggregateId == productB
            && row.Payload["tenant_id"]?.ToString() == tenantB.ToString("D"));
    }

    /// <summary>Транзакция, пришедшая после начала деактивации, перечитывает состояние после освобождения блокировки.</summary>
    [Fact]
    public async Task RejectsWaitingWriterAfterDeactivationCommitAcrossTenantsAsync()
    {
        await using var host = new CatalogApiTestHost();
        await host.StartAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var cancellation = deadline.Token;
        var actor = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        host.Users[actor] = ("user", true);
        await host.GrantAsync(actor);
        await host.GrantAsync(actor, tenantB);
        using var clientA = host.Client();
        using var clientB = host.Client(tenantB);
        var token = new AuthenticationHeaderValue("Bearer", host.Token(actor));
        clientA.DefaultRequestHeaders.Authorization = token;
        clientB.DefaultRequestHeaders.Authorization = token;
        var productA = await CreateAsync(clientA, "Original A");
        var productB = await CreateAsync(clientB, "Original B");

        var store = host.TenantStore;
        await using var deactivation = await store.BeginTenantAsync(host.TenantId, null, null, cancellation);
        Assert.True(await deactivation.Owners.ApplyAsync(actor, null, false, 2, cancellation));
        var pathA = $"/api/v1/products/{productA}";
        var pathB = $"/api/v1/products/{productB}";
        var waiting = clientB.PatchAsJsonAsync(pathB, new { name = "Must not commit" }, cancellation);
        await WaitForOwnerLockAsync(host.ConnectionString, waiting, cancellation);
        Assert.False(waiting.IsCompleted);
        await deactivation.CommitAsync(cancellation);
        using var rejected = await waiting;
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);

        using var create = await clientA.PostAsJsonAsync("/api/v1/products",
            new { name = "Blocked", category = "Books", price = 12 }, cancellation);
        using var update = await clientA.PatchAsJsonAsync(pathA, new { price = 95 }, cancellation);
        using var activate = await clientA.PatchAsync(pathA + "/activate", null, cancellation);
        using var deactivate = await clientA.PatchAsync(pathA + "/deactivate", null, cancellation);
        using var delete = await clientB.DeleteAsync(pathB, cancellation);
        Assert.All(new[] { create, update, activate, deactivate, delete },
            response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));

        await using var read = await store.BeginTenantAsync(tenantB, null, null, cancellation);
        var id = ProductId.Create(productB).Value;
        Assert.Equal("Original B", (await read.Products.GetSnapshotAsync(id, cancellation))!.Name.Value);
        Assert.Single(await read.Audit.GetByProductAsync(productB, cancellation));
    }

    /// <summary>gRPC использует тот же реестр членства и tenant-фильтр в котировках.</summary>
    [Fact]
    public async Task GrpcQuoteChecksTenantAndFiltersTheProductAsync()
    {
        await using var host = new CatalogApiTestHost();
        await host.StartAsync();
        var actor = Guid.NewGuid();
        var otherTenant = Guid.NewGuid();
        host.Users[actor] = ("user", true);
        await host.GrantAsync(actor);
        await host.GrantAsync(actor, otherTenant);
        var token = host.Token(actor);
        using var http = host.Client();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var productId = await CreateAsync(http, "Quoted item");

        using var channel = GrpcChannel.ForAddress(host.GrpcAddress);
        var client = new CatalogQuoteService.CatalogQuoteServiceClient(channel);
        var request = new GetCheckoutQuoteRequest { ProductId = productId.ToString("D"), Quantity = 1 };
        var quote = await QuoteAsync(host.TenantId);
        Assert.Equal(1200, quote.UnitPriceKopecks);

        var foreign = await Assert.ThrowsAsync<RpcException>(() => QuoteAsync(otherTenant));
        Assert.Equal(StatusCode.NotFound, foreign.StatusCode);
        var nonMember = await Assert.ThrowsAsync<RpcException>(() => QuoteAsync(Guid.NewGuid()));
        Assert.Equal(StatusCode.PermissionDenied, nonMember.StatusCode);
        var missing = await Assert.ThrowsAsync<RpcException>(() => QuoteAsync(null));
        Assert.Equal(StatusCode.InvalidArgument, missing.StatusCode);

        async Task<GetCheckoutQuoteReply> QuoteAsync(Guid? tenantId)
        {
            var headers = new Metadata { { "authorization", $"Bearer {token}" } };
            if (tenantId.HasValue)
            {
                headers.Add("x-catalog-tenant", tenantId.Value.ToString("D"));
            }

            return await client.GetCheckoutQuoteAsync(request, headers, deadline: DateTime.UtcNow.AddSeconds(5));
        }
    }

    private static async Task<Guid> CreateAsync(HttpClient client, string name)
    {
        using var result = await client.PostAsJsonAsync("/api/v1/products", new { name, category = "Books", price = 12 });
        Assert.Equal(HttpStatusCode.Created, result.StatusCode);
        return (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetGuid();
    }

    private static async Task<Guid> ReadOneListedProductAsync(HttpClient client)
    {
        using var result = await client.GetAsync("/api/v1/products");
        result.EnsureSuccessStatusCode();
        var body = await result.Content.ReadFromJsonAsync<JsonElement>();
        return Assert.Single(body.GetProperty("data").EnumerateArray()).GetProperty("id").GetGuid();
    }

    private static async Task WaitForOwnerLockAsync(string connectionString, Task<HttpResponseMessage> waiting, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM pg_stat_activity
                WHERE datname = current_database() AND pid <> pg_backend_pid()
                  AND wait_event_type = 'Lock' AND query ILIKE '%owner_read_model%'
            )
            """, connection);
        while (await command.ExecuteScalarAsync(cancellationToken) is false)
        {
            if (waiting.IsCompleted)
            {
                using var earlyResponse = await waiting;
                Assert.Fail($"Writer completed before waiting for the barrier: {(int)earlyResponse.StatusCode} "
                    + await earlyResponse.Content.ReadAsStringAsync(cancellationToken));
            }

            await Task.Delay(TimeSpan.FromMilliseconds(25), cancellationToken);
        }
    }
}
