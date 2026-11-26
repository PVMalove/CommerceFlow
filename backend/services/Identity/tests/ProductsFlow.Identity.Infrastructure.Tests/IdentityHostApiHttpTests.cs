using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using ProductsFlow.Identity.Application;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Host.Api;
using ProductsFlow.Identity.Host.Api.Endpoints.Health;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Security.Identity.Configuration;
using ProductsFlow.Security.Identity.Tokens;

namespace ProductsFlow.Identity.Infrastructure.Tests;

/// <summary>Loopback Kestrel HTTP-тесты REPR Minimal API <c>ProductsFlow.Identity.Host.Api</c> (без Docker).</summary>
public sealed class IdentityHostApiHttpTests
{
    private const string Issuer = "https://sso.example.test/realms/productsflow";

    /// <summary>Проверяет маршруты деактивации, реактивации, привязок Keycloak (включая 400 валидацию), сверок, /me и /health/*.</summary>
    [Fact]
    public async Task AllEndpointsEnforceAuthValidationSnakeCaseJsonAndNoStoreHeader()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "identity-test-key" };
        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(key);
        var jwksJson = JsonSerializer.Serialize(new
        {
            keys = new[]
            {
                new { kty = jwk.Kty, kid = jwk.Kid, use = "sig", alg = "RS256", n = jwk.N, e = jwk.E }
            }
        });

        var stores = new InMemoryIdentityStores();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        builder.Services.AddIdentityApplication();
        builder.Services.AddSingleton<IIdentityDeactivationStore>(stores);
        builder.Services.AddSingleton<IIdentityReactivationStore>(stores);
        builder.Services.AddSingleton<IIdentityKeycloakLinkStore>(stores);
        builder.Services.AddSingleton<IIdentityKeycloakReconciliationStore>(stores);
        builder.Services.AddSingleton<IIdentityProfileReader>(stores);

        builder.Services.Configure<IdentityTokenOptions>(options =>
        {
            options.BaseAddress = new Uri(Issuer + "/");
            options.UseKeycloak = true;
            options.Issuer = Issuer;
            options.Audience = "identity-api";
        });
        builder.Services.AddSingleton(new JwksAccessTokenVerifier(
            new StaticHttpClientFactory(new StaticOidcHandler(Issuer, jwksJson)),
            Microsoft.Extensions.Options.Options.Create(new IdentityTokenOptions
            {
                BaseAddress = new Uri(Issuer + "/"),
                UseKeycloak = true,
                Issuer = Issuer,
                Audience = "identity-api"
            }),
            TimeProvider.System));

        builder.Services.AddIdentityApiTransport();
        builder.Services.AddHealthChecks().AddCheck("stub-ready", () => HealthCheckResult.Healthy(), [GetReadinessEndpoint.ReadyTag]);

        await using var app = builder.Build();
        app.MapIdentityApi();
        await app.StartAsync();

        var address = app.Urls.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address) };

        // Health probes
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);

        var adminId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var subjectId = Guid.NewGuid();

        // Missing token -> 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PatchAsync($"/api/v1/users/{userId:D}/deactivate", null)).StatusCode);

        var adminToken = IssueToken(key, adminId, "identity-api", "admin-cli");
        var profileToken = IssueToken(key, userId, "identity-profile", "catalog-api");

        // Profile token rejected on admin route
        using (var wrongAud = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/users/{userId:D}/deactivate"))
        {
            wrongAud.Headers.Authorization = new AuthenticationHeaderValue("Bearer", profileToken);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(wrongAud)).StatusCode);
        }

        // Deactivate -> 202 + Location + Cache-Control: no-store
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        using var deactRes = await client.PatchAsync($"/api/v1/users/{userId:D}/deactivate", null);
        Assert.Equal(HttpStatusCode.Accepted, deactRes.StatusCode);
        Assert.Equal("no-store", deactRes.Headers.CacheControl?.ToString());
        Assert.NotNull(deactRes.Headers.Location);
        Assert.True(deactRes.Headers.Contains("X-Request-ID"));

        using var deactStatusRes = await client.GetAsync(deactRes.Headers.Location!);
        Assert.Equal(HttpStatusCode.OK, deactStatusRes.StatusCode);
        var deactJson = await deactStatusRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pending", deactJson.GetProperty("data").GetProperty("status").GetString());

        // Reactivate -> 202 + status
        using var reactRes = await client.PatchAsync($"/api/v1/users/{userId:D}/activate", null);
        Assert.Equal(HttpStatusCode.Accepted, reactRes.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(reactRes.Headers.Location!)).StatusCode);

        // Keycloak link validation (empty subject -> 400 from Application ValidationCommandHandlerDecorator)
        using var invalidLinkRes = await client.PutAsJsonAsync($"/api/v1/users/{userId:D}/keycloak-link",
            new { issuer = Issuer, subject = Guid.Empty });
        Assert.Equal(HttpStatusCode.BadRequest, invalidLinkRes.StatusCode);

        // Keycloak link create -> 201 + GET 200
        using var createdLinkRes = await client.PutAsJsonAsync($"/api/v1/users/{userId:D}/keycloak-link",
            new { issuer = Issuer, subject = subjectId });
        Assert.Equal(HttpStatusCode.Created, createdLinkRes.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/users/{userId:D}/keycloak-link")).StatusCode);

        // Single + batch reconciliations
        using var recRes = await client.PostAsync($"/api/v1/users/{userId:D}/keycloak-reconciliations", null);
        Assert.Equal(HttpStatusCode.Accepted, recRes.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(recRes.Headers.Location!)).StatusCode);

        using var batchRes = await client.PostAsync("/api/v1/keycloak/reconciliations/historical-deactivations?limit=25", null);
        Assert.Equal(HttpStatusCode.Accepted, batchRes.StatusCode);

        // GET /api/v1/users/me with profile token
        using var meReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/me");
        meReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", profileToken);
        using var meRes = await client.SendAsync(meReq);
        Assert.Equal(HttpStatusCode.OK, meRes.StatusCode);
        var meJson = await meRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(userId, meJson.GetProperty("data").GetProperty("id").GetGuid());
        Assert.Equal("user", meJson.GetProperty("data").GetProperty("role").GetString());
        Assert.True(meJson.GetProperty("data").GetProperty("is_active").GetBoolean());
    }

    private static string IssueToken(RsaSecurityKey key, Guid userId, string audience, string azp)
    {
        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            NotBefore = now.AddMinutes(-1),
            Expires = now.AddMinutes(5),
            Subject = new ClaimsIdentity(
            [
                new Claim("sub", Guid.NewGuid().ToString("D")),
                new Claim("typ", "Bearer"),
                new Claim("jti", Guid.NewGuid().ToString("D")),
                new Claim("iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
                new Claim("pf_user_id", userId.ToString("D")),
                new Claim("azp", azp)
            ]),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
        };
        return new JwtSecurityTokenHandler().CreateEncodedJwt(descriptor);
    }

    private sealed class StaticHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StaticOidcHandler(string issuer, string jwksJson) : HttpMessageHandler
    {
        private readonly string discoveryJson = JsonSerializer.Serialize(new
        {
            issuer,
            jwks_uri = issuer + "/protocol/openid-connect/certs"
        });

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.RequestUri?.AbsolutePath.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal) == true
                ? this.discoveryJson
                : jwksJson;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class InMemoryIdentityStores :
        IIdentityDeactivationStore,
        IIdentityReactivationStore,
        IIdentityKeycloakLinkStore,
        IIdentityKeycloakReconciliationStore,
        IIdentityProfileReader
    {
        private readonly Dictionary<Guid, KeycloakLinkView> links = [];

        public Task<Result<Guid, DomainError>> RequestDeactivationAsync(Guid userId, Guid actorId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<Guid, DomainError>(Guid.NewGuid()));

        public Task<Result<DeactivationOperationView, DomainError>> GetDeactivationOperationAsync(
            Guid actorId, Guid userId, Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<DeactivationOperationView, DomainError>(
                new DeactivationOperationView(operationId, userId, DateTimeOffset.UtcNow, null, null, null, null)));

        public Task<Result<Guid, DomainError>> RequestReactivationAsync(Guid userId, Guid actorId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<Guid, DomainError>(Guid.NewGuid()));

        public Task<Result<ReactivationOperationView, DomainError>> GetReactivationOperationAsync(
            Guid actorId, Guid userId, Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<ReactivationOperationView, DomainError>(
                new ReactivationOperationView(operationId, userId, DateTimeOffset.UtcNow, null, null, null)));

        public Task<Result<ProvisionKeycloakLinkView, DomainError>> ProvisionLinkAsync(
            Guid userId, string issuer, Guid subject, Guid actorId, string trustedAuthority, CancellationToken cancellationToken = default)
        {
            var view = new KeycloakLinkView(userId, issuer, subject, DateTimeOffset.UtcNow, null);
            this.links[userId] = view;
            return Task.FromResult(Result.Success<ProvisionKeycloakLinkView, DomainError>(
                new ProvisionKeycloakLinkView(view, Guid.NewGuid(), Created: true)));
        }

        public Task<Result<KeycloakLinkView, DomainError>> GetLinkAsync(Guid actorId, Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(this.links.TryGetValue(userId, out var link)
                ? Result.Success<KeycloakLinkView, DomainError>(link)
                : Result.Failure<KeycloakLinkView, DomainError>(DomainError.NotFound("keycloak_link_not_found", "Not found")));

        public Task<Result<Guid, DomainError>> RequestReconciliationAsync(Guid userId, Guid actorId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<Guid, DomainError>(Guid.NewGuid()));

        public Task<Result<HistoricalReconciliationBatchView, DomainError>> EnqueueHistoricalDeactivationsAsync(
            Guid actorId, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<HistoricalReconciliationBatchView, DomainError>(
                new HistoricalReconciliationBatchView(2, [Guid.NewGuid(), Guid.NewGuid()])));

        public Task<Result<KeycloakReconciliationView, DomainError>> GetReconciliationAsync(
            Guid actorId, Guid userId, Guid reconciliationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<KeycloakReconciliationView, DomainError>(
                new KeycloakReconciliationView(reconciliationId, userId, DateTimeOffset.UtcNow, null, null, null)));

        public Task<Result<UserProfileView, DomainError>> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<UserProfileView, DomainError>(new UserProfileView(userId, "user", true)));
    }
}
