using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using ProductsFlow.Identity.Host.Api;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Identity.Infrastructure.Transactions;
using ProductsFlow.Support.Application.Identity;
using ProductsFlow.Support.Infrastructure;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>Проверяет единый Keycloak OIDC и Standard Token Exchange между Support и Identity API.</summary>
public sealed class IdentitySupportKeycloakIntegrationTests
{
    /// <summary>Support проверяет aud=support-api, обменивает токен на identity-profile (azp=support-api) и отклоняет чужие аудитории и деактивированных.</summary>
    [Fact]
    public async Task SupportExchangesTokenForProfileAndRejectsCrossServiceAudiencesAsync()
    {
        await using var pg = TestInfrastructure.PostgreSql("identity");
        await pg.StartAsync();
        await using var identityDb = NpgsqlDataSource.Create(pg.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(identityDb);

        var admin = User.Register(Email.Create("sup-admin@example.test").Value, "test-hash");
        Assert.True(admin.ChangeRole(Role.Admin).IsSuccess);
        var customer = User.Register(Email.Create("sup-user@example.test").Value, "test-hash");
        await using (var unit = await PostgresIdentityUnitOfWork.BeginAsync(identityDb))
        {
            await unit.Users.AddAsync(admin);
            await unit.Users.AddAsync(customer);
            await unit.CommitAsync();
        }

        await using var oidc = new TestRealm();
        await oidc.StartAsync();

        var identityBuilder = CreateHost();
        identityBuilder.Configuration["ConnectionStrings:Identity"] = pg.GetConnectionString();
        identityBuilder.Configuration["Keycloak:Authority"] = oidc.Issuer;
        identityBuilder.Services.AddIdentityApi(identityBuilder.Configuration, allowLoopbackHttp: true);
        await using var identity = identityBuilder.Build();
        identity.MapIdentityApi();
        await identity.StartAsync();

        var identityAddress = new Uri(identity.Urls.Single());
        var supportConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Keycloak:Authority"] = oidc.Issuer,
                ["Keycloak:SupportClientSecret"] = TestRealm.SupportClientSecret
            })
            .Build();
        var supportServices = new ServiceCollection();
        supportServices.AddLogging();
        supportServices.AddSupportIdentity(supportConfig, identityAddress, allowLoopbackHttp: true);
        await using var supportProvider = supportServices.BuildServiceProvider();
        var gateway = supportProvider.GetRequiredService<ISupportIdentity>();

        // Reject cross-service audiences before touching token exchange.
        Assert.Null(await gateway.ResolveAsync(oidc.Token(admin.Id, "catalog-api"), default));
        Assert.Null(await gateway.ResolveAsync(oidc.Token(admin.Id, "order-api"), default));
        Assert.Null(await gateway.ResolveAsync(oidc.Token(admin.Id, "identity-api"), default));
        Assert.Null(await gateway.ResolveAsync(oidc.Token(admin.Id, "identity-profile", azp: "support-api"), default));
        Assert.Equal(0, oidc.Exchanges);

        // Valid support-api tokens exchange to identity-profile (azp=support-api) and resolve domain roles.
        var resolvedAdmin = await gateway.ResolveAsync(oidc.Token(admin.Id, "support-api"), default);
        Assert.NotNull(resolvedAdmin);
        Assert.Equal(admin.Id, resolvedAdmin!.Id);
        Assert.True(resolvedAdmin.IsOperator);

        var resolvedUser = await gateway.ResolveAsync(oidc.Token(customer.Id, "support-api"), default);
        Assert.NotNull(resolvedUser);
        Assert.Equal(customer.Id, resolvedUser!.Id);
        Assert.False(resolvedUser.IsOperator);
        Assert.Equal(2, oidc.Exchanges);

        // Identity /me accepts both catalog-api and support-api azp, and rejects order-api / support-web.
        using var identityHttp = new HttpClient { BaseAddress = identityAddress };
        using var catalogProfile = await SendMeAsync(identityHttp, oidc.Token(customer.Id, "identity-profile", azp: "catalog-api"));
        Assert.Equal(HttpStatusCode.OK, catalogProfile.StatusCode);
        using var supportProfile = await SendMeAsync(identityHttp, oidc.Token(customer.Id, "identity-profile", azp: "support-api"));
        Assert.Equal(HttpStatusCode.OK, supportProfile.StatusCode);
        using var orderProfile = await SendMeAsync(identityHttp, oidc.Token(customer.Id, "identity-profile", azp: "order-api"));
        Assert.Equal(HttpStatusCode.Unauthorized, orderProfile.StatusCode);
        using var browserProfile = await SendMeAsync(identityHttp, oidc.Token(customer.Id, "identity-profile", azp: "support-web"));
        Assert.Equal(HttpStatusCode.Unauthorized, browserProfile.StatusCode);

        // Deactivated user in Identity must be rejected even with a still-valid JWT.
        await using (var deactivate = await PostgresIdentityUnitOfWork.BeginAsync(identityDb))
        {
            var stored = await deactivate.Users.GetForUpdateAsync(customer.Id);
            Assert.True(stored!.Deactivate().IsSuccess);
            await deactivate.Users.SaveAsync(stored);
            await deactivate.CommitAsync();
        }

        Assert.Null(await gateway.ResolveAsync(oidc.Token(customer.Id, "support-api"), default));

        await identity.StopAsync();
    }

    private static WebApplicationBuilder CreateHost()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        return builder;
    }

    private static async Task<HttpResponseMessage> SendMeAsync(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private sealed class TestRealm : IAsyncDisposable
    {
        internal const string SupportClientSecret = "fixture-support-secret";
        private readonly RSA rsa = RSA.Create(2048);
        private readonly ConcurrentDictionary<Guid, Guid> subjects = new();
        private WebApplication? app;
        private int exchanges;

        internal string Issuer => app!.Urls.Single() + "/realms/productsflow";
        internal int Exchanges => Volatile.Read(ref exchanges);

        internal string Token(Guid actor, string audience, string azp = "support-web")
        {
            var now = DateTime.UtcNow;
            var claims = new List<Claim>
            {
                new("sub", subjects.GetOrAdd(actor, static _ => Guid.NewGuid()).ToString("D")),
                new("jti", Guid.NewGuid().ToString("D")),
                new("typ", "Bearer"),
                new("azp", azp),
                new("iat", new DateTimeOffset(now).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ClaimValueTypes.Integer64),
                new("pf_user_id", actor.ToString("D"))
            };
            var token = new JwtSecurityToken(Issuer, audience, claims, now.AddSeconds(-5), now.AddMinutes(2),
                new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "realm-key" }, SecurityAlgorithms.RsaSha256));
            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        internal async Task StartAsync()
        {
            app = CreateHost().Build();
            app.MapGet("/realms/productsflow/.well-known/openid-configuration", () =>
                Results.Json(new { issuer = Issuer, jwks_uri = Issuer + "/protocol/openid-connect/certs" }));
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
                if (form["grant_type"] != "urn:ietf:params:oauth:grant-type:token-exchange"
                    || form["client_secret"] != SupportClientSecret
                    || form["client_id"] != "support-api"
                    || form["audience"] != "identity-profile"
                    || form["scope"] != "identity-profile"
                    || incoming.Audiences.Single() != "support-api")
                {
                    return Results.BadRequest();
                }

                var actor = Guid.Parse(incoming.Claims.Single(claim => claim.Type == "pf_user_id").Value);
                return Results.Json(new
                {
                    access_token = Token(actor, "identity-profile", azp: "support-api"),
                    issued_token_type = "urn:ietf:params:oauth:token-type:access_token",
                    token_type = "Bearer"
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
