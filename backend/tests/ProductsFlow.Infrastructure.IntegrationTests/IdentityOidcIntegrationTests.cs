using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using ProductsFlow.Catalog.Api;
using ProductsFlow.Catalog.Application.OwnerProjection;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Infrastructure;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Identity.Host.Api;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Infrastructure.Transactions;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>Проверяет HTTP Identity и Catalog с PostgreSQL и подписанным OIDC-контрактом Keycloak.</summary>
public sealed class IdentityOidcIntegrationTests
{
    /// <summary>Авторизует отдельные audiences, применяет барьер и возвращает сохранённый статус операции.</summary>
    [Fact]
    public async Task SeparatesAudiencesAndCompletesOperationOnlyAfterCatalogBarrierAsync()
    {
        await using var pg = TestInfrastructure.PostgreSql("identity");
        await pg.StartAsync();
        await using var identityDb = NpgsqlDataSource.Create(pg.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(identityDb);
        await using (var create = identityDb.CreateCommand("CREATE DATABASE catalog"))
        {
            await create.ExecuteNonQueryAsync();
        }

        var catalogDb = new NpgsqlConnectionStringBuilder(pg.GetConnectionString()) { Database = "catalog" }.ConnectionString;
        var tenant = Guid.NewGuid();
        var owner = User.Register(Email.Create("oidc-owner@example.test").Value, "test-hash");
        var admin = User.Register(Email.Create("oidc-admin@example.test").Value, "test-hash");
        Assert.True(admin.ChangeRole(Role.Admin).IsSuccess);
        await using (var unit = await PostgresIdentityUnitOfWork.BeginAsync(identityDb))
        {
            await unit.Users.AddAsync(owner);
            await unit.Users.AddAsync(admin);
            await unit.CommitAsync();
        }

        await IdentityKeycloakRevocationFixture.LinkAsync(identityDb, owner.Id);
        await using (var database = new CatalogDbContext(
                         new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql(catalogDb).Options))
        {
            await database.Database.MigrateAsync();
            database.TenantMemberships.Add(new CatalogTenantMembership { TenantId = tenant, UserId = owner.Id });
            await database.SaveChangesAsync();
        }

        await using var oidc = new TestRealm(owner.Id);
        await oidc.StartAsync();
        var identityBuilder = CreateHost();
        identityBuilder.Configuration["ConnectionStrings:Identity"] = pg.GetConnectionString();
        identityBuilder.Configuration["Keycloak:Authority"] = oidc.Issuer;
        identityBuilder.Services.AddIdentityApi(identityBuilder.Configuration, allowLoopbackHttp: true);
        await using var identity = identityBuilder.Build();
        identity.MapIdentityApi();
        await identity.StartAsync();

        var catalogBuilder = CreateHost();
        catalogBuilder.Configuration["Keycloak:Authority"] = oidc.Issuer;
        catalogBuilder.Configuration["Keycloak:CatalogClientSecret"] = TestRealm.TestClientSecret;
        catalogBuilder.Configuration["Identity:BaseAddress"] = identity.Urls.Single();
        catalogBuilder.Services.AddCatalogKeycloakHttpApi(catalogDb, catalogBuilder.Configuration, allowLoopbackHttp: true);
        await using var catalog = catalogBuilder.Build();
        catalog.MapCatalogHttpApi();
        await catalog.StartAsync();

        using var identityHttp = new HttpClient { BaseAddress = new Uri(identity.Urls.Single()) };
        using var catalogHttp = new HttpClient { BaseAddress = new Uri(catalog.Urls.Single()) };
        catalogHttp.DefaultRequestHeaders.Add("X-Catalog-Tenant", tenant.ToString("D"));
        var adminToken = oidc.Token(admin.Id, "identity-api");
        var ownerToken = oidc.Token(owner.Id, "catalog-api");
        var requestPath = $"/api/v1/users/{owner.Id:D}/deactivate";

        using var anonymous = await SendAsync(identityHttp, HttpMethod.Patch, requestPath, null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var wrongRecipient = await SendAsync(identityHttp, HttpMethod.Patch, requestPath, ownerToken);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongRecipient.StatusCode);
        using var profileEscalation = await SendAsync(identityHttp, HttpMethod.Patch, requestPath,
            oidc.Token(admin.Id, "identity-profile"));
        Assert.Equal(HttpStatusCode.Unauthorized, profileEscalation.StatusCode);
        using var foreignProfileClient = await SendAsync(identityHttp, HttpMethod.Get, "/api/v1/users/me",
            oidc.Token(admin.Id, "identity-profile", azp: "productsflow-test-ui"));
        Assert.Equal(HttpStatusCode.Unauthorized, foreignProfileClient.StatusCode);
        using var nonAdmin = await SendAsync(identityHttp, HttpMethod.Patch, requestPath,
            oidc.Token(owner.Id, "identity-api"));
        Assert.Equal(HttpStatusCode.Forbidden, nonAdmin.StatusCode);
        using var wrongType = await SendAsync(identityHttp, HttpMethod.Patch, requestPath,
            oidc.Token(admin.Id, "identity-api", tokenType: "ID"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongType.StatusCode);
        using var wrongIssuer = await SendAsync(identityHttp, HttpMethod.Patch, requestPath,
            oidc.Token(admin.Id, "identity-api", issuer: oidc.Issuer + "-other"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongIssuer.StatusCode);
        using var missingBinding = await SendAsync(identityHttp, HttpMethod.Patch, requestPath,
            oidc.Token(admin.Id, "identity-api", includeBinding: false));
        Assert.Equal(HttpStatusCode.Unauthorized, missingBinding.StatusCode);
        using var multipleAudiences = await SendAsync(identityHttp, HttpMethod.Patch, requestPath,
            oidc.Token(admin.Id, "identity-api", alsoAudience: "identity-profile"));
        Assert.Equal(HttpStatusCode.Unauthorized, multipleAudiences.StatusCode);

        var productPath = "/api/v1/products";
        var payload = new { name = "OIDC product", price = 10, category = "Books" };
        using var wrongCatalogAudience = await SendAsync(catalogHttp, HttpMethod.Post, productPath, adminToken, payload);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongCatalogAudience.StatusCode);
        using var coldCreate = await SendAsync(catalogHttp, HttpMethod.Post, productPath, ownerToken, payload);
        Assert.Equal(HttpStatusCode.Created, coldCreate.StatusCode);
        var product = await DataAsync(coldCreate);
        Assert.Equal(owner.Id, product.GetProperty("user_id").GetGuid());
        Assert.Equal(1, oidc.Exchanges);
        using var warmCreate = await SendAsync(catalogHttp, HttpMethod.Post, productPath, ownerToken, payload);
        Assert.Equal(HttpStatusCode.Created, warmCreate.StatusCode);
        Assert.Equal(1, oidc.Exchanges);

        using var accepted = await SendAsync(identityHttp, HttpMethod.Patch, requestPath, adminToken);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var operation = await DataAsync(accepted);
        var operationId = operation.GetProperty("operation_id").GetGuid();
        var location = accepted.Headers.Location!.OriginalString;
        Assert.Equal("pending", operation.GetProperty("status").GetString());
        using var repeated = await SendAsync(identityHttp, HttpMethod.Patch, requestPath, adminToken);
        Assert.Equal(accepted.Headers.Location, repeated.Headers.Location);
        using var stillPending = await SendAsync(identityHttp, HttpMethod.Get, location, adminToken);
        Assert.Equal("pending", (await DataAsync(stillPending)).GetProperty("status").GetString());
        Assert.True(stillPending.Headers.CacheControl!.NoStore);
        using var foreignOperation = await SendAsync(identityHttp, HttpMethod.Get,
            $"/api/v1/users/{admin.Id:D}/deactivation-operations/{operationId:D}", adminToken);
        Assert.Equal(HttpStatusCode.NotFound, foreignOperation.StatusCode);

        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        await using var services = new ServiceCollection().AddCatalogInfrastructure(catalogDb).BuildServiceProvider();
        var handler = new ApplyIdentityEventHandler(services.GetRequiredService<ICatalogUnitOfWorkFactory>(), new(), proof);
        var catalogRequest = await ReadEventAsync(identityDb, OwnerBarrierProof.RequestEventType);
        Assert.True((await handler.Handle(new(catalogRequest), CancellationToken.None)).IsSuccess);
        using var rejected = await SendAsync(catalogHttp, HttpMethod.Post, productPath, ownerToken, payload);
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
        using var pendingBeforeConfirmation = await SendAsync(identityHttp, HttpMethod.Get, location, adminToken);
        Assert.Equal("pending", (await DataAsync(pendingBeforeConfirmation)).GetProperty("status").GetString());

        await using var source = NpgsqlDataSource.Create(catalogDb);
        var confirmation = await ReadEventAsync(source, OwnerBarrierProof.EventType);
        Assert.True(await new CatalogBarrierConfirmationHandler(identityDb, proof).ApplyConfirmationAsync(confirmation));
        using var waitingForKeycloak = await SendAsync(identityHttp, HttpMethod.Get, location, adminToken);
        var progress = await DataAsync(waitingForKeycloak);
        Assert.Equal("pending", progress.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, progress.GetProperty("catalog_committed_at").ValueKind);
        Assert.Equal(JsonValueKind.Null, progress.GetProperty("keycloak_revoked_at").ValueKind);
        Assert.True(await IdentityKeycloakRevocationFixture.AcknowledgeAsync(identityDb));

        using var completed = await SendAsync(identityHttp, HttpMethod.Get, location, adminToken);
        var result = await DataAsync(completed);
        Assert.Equal("completed", result.GetProperty("status").GetString());
        Assert.Equal(operationId, result.GetProperty("operation_id").GetGuid());
        Assert.NotEqual(JsonValueKind.Null, result.GetProperty("completed_at").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, result.GetProperty("keycloak_revoked_at").ValueKind);
        using var completedRequest = await SendAsync(identityHttp, HttpMethod.Patch, requestPath, adminToken);
        Assert.Equal(HttpStatusCode.Conflict, completedRequest.StatusCode);
        await using (var reactivate = await PostgresIdentityUnitOfWork.BeginAsync(identityDb))
        {
            var activeOwner = await reactivate.Users.GetForUpdateAsync(owner.Id);
            Assert.True(activeOwner!.Activate().IsSuccess);
            await reactivate.Users.SaveAsync(activeOwner);
            await reactivate.CommitAsync();
        }

        using var newOperation = await SendAsync(identityHttp, HttpMethod.Patch, requestPath, adminToken);
        Assert.Equal(HttpStatusCode.Accepted, newOperation.StatusCode);
        Assert.NotEqual(location, newOperation.Headers.Location?.OriginalString);
        using var historical = await SendAsync(identityHttp, HttpMethod.Get, location, adminToken);
        Assert.Equal("completed", (await DataAsync(historical)).GetProperty("status").GetString());
        Assert.Equal(2, oidc.MetadataReads);

        await catalog.StopAsync();
        await identity.StopAsync();
    }

    private static WebApplicationBuilder CreateHost()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        return builder;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method,
        string path, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }

    private static async Task<IncomingEvent> ReadEventAsync(NpgsqlDataSource source, string type)
    {
        await using var command = source.CreateCommand("SELECT id, payload::text FROM outbox_messages WHERE event_type = @type");
        command.Parameters.AddWithValue("type", type);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new IncomingEvent(Encoding.UTF8.GetBytes(reader.GetString(1)),
            reader.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture),
            type, type, new Dictionary<string, string>());
    }

    private sealed class TestRealm(Guid ownerId) : IAsyncDisposable
    {
        internal const string TestClientSecret = "fixture-client-secret";
        private readonly RSA rsa = RSA.Create(2048);
        private readonly ConcurrentDictionary<Guid, Guid> subjects = new();
        private WebApplication? app;
        private int exchanges;
        private int metadataReads;

        internal string Issuer => app!.Urls.Single() + "/realms/productsflow";
        internal int Exchanges => Volatile.Read(ref exchanges);
        internal int MetadataReads => Volatile.Read(ref metadataReads);

        internal string Token(Guid actor, string audience, string tokenType = "Bearer", string? issuer = null,
            bool includeBinding = true, string? alsoAudience = null, string? azp = null)
        {
            var now = DateTime.UtcNow;
            var claims = new List<Claim>
            {
                new("sub", subjects.GetOrAdd(actor, static _ => Guid.NewGuid()).ToString("D")),
                new("jti", Guid.NewGuid().ToString("D")),
                new("typ", tokenType),
                new("azp", azp ?? (audience == "identity-profile" ? "catalog-api" : "productsflow-test-ui")),
                new("iat", new DateTimeOffset(now).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ClaimValueTypes.Integer64),
                new("role", "admin")
            };
            if (includeBinding)
            {
                claims.Add(new Claim("pf_user_id", actor.ToString("D")));
            }

            if (alsoAudience is not null)
            {
                claims.Add(new Claim("aud", alsoAudience));
            }

            var token = new JwtSecurityToken(issuer ?? Issuer, audience, claims, now.AddSeconds(-5), now.AddMinutes(2),
                new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "realm-key" }, SecurityAlgorithms.RsaSha256));
            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        internal async Task StartAsync()
        {
            app = CreateHost().Build();
            app.MapGet("/realms/productsflow/.well-known/openid-configuration", () =>
            {
                Interlocked.Increment(ref metadataReads);
                return Results.Json(new { issuer = Issuer, jwks_uri = Issuer + "/protocol/openid-connect/certs" });
            });
            app.MapGet("/realms/productsflow/protocol/openid-connect/certs", () =>
            {
                var key = rsa.ExportParameters(false);
                return Results.Json(new
                {
                    keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = "realm-key",
                        n = Base64UrlEncoder.Encode(key.Modulus!), e = Base64UrlEncoder.Encode(key.Exponent!) } }
                });
            });
            app.MapPost("/realms/productsflow/protocol/openid-connect/token", async (HttpContext context) =>
            {
                Interlocked.Increment(ref exchanges);
                var form = await context.Request.ReadFormAsync();
                var incoming = new JwtSecurityTokenHandler().ReadJwtToken(form["subject_token"]!);
                if (form["grant_type"] != "urn:ietf:params:oauth:grant-type:token-exchange" ||
                    form["client_secret"] != TestClientSecret || form["client_id"] != "catalog-api" ||
                    form["audience"] != "identity-profile" || form["scope"] != "identity-profile" ||
                    incoming.Audiences.Single() != "catalog-api")
                {
                    return Results.BadRequest();
                }

                return Results.Json(new
                {
                    access_token = Token(ownerId, "identity-profile"),
                    issued_token_type = "urn:ietf:params:oauth:token-type:access_token", token_type = "Bearer"
                });
            });
            await app.StartAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (app is not null)
            {
                await app.DisposeAsync();
            }

            rsa.Dispose();
        }
    }
}
