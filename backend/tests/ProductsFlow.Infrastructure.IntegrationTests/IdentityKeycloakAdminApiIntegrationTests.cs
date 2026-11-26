using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotNet.Testcontainers.Builders;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Keycloak;
using ProductsFlow.Support.Infrastructure.Identity;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>Проверяет Admin REST, отзыв сессий, запрет и восстановление выдачи токенов на реальном Keycloak.</summary>
public sealed class IdentityKeycloakAdminApiIntegrationTests
{
    /// <summary>Два запуска отзыва закрывают выдачу токенов, а два запуска реактивации идемпотентно возвращают доступ.</summary>
    [Fact]
    public async Task RepeatedRevocationBlocksLoginRefreshAndExchangeAsync()
    {
        const int containerPort = 8080;
        const string workerClient = "identity-revocation";
        var userId = Guid.NewGuid();
        var password = Guid.NewGuid().ToString("N");
        var revocationSecret = Guid.NewGuid().ToString("N");
        var exchangeSecret = Guid.NewGuid().ToString("N");
        var supportSecret = Guid.NewGuid().ToString("N");
        var realm = PrepareRealm(userId, password, revocationSecret, exchangeSecret, supportSecret);
        await using var keycloak = new ContainerBuilder("quay.io/keycloak/keycloak:26.8.2")
            .WithCommand("start-dev", "--import-realm")
            .WithPortBinding(containerPort, true)
            .WithEnvironment("JAVA_OPTS_KC_HEAP", "-Xms128m -Xmx512m")
            .WithResourceMapping(Encoding.UTF8.GetBytes(realm.ToJsonString()),
                FilePath.Of("/opt/keycloak/data/import/productsflow-realm.json"))
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request
                .ForPort(containerPort).ForPath("/realms/productsflow/.well-known/openid-configuration")))
            .Build();
        await keycloak.StartAsync();

        var server = $"http://{keycloak.Hostname}:{keycloak.GetMappedPublicPort(containerPort)}";
        var issuer = server + "/realms/productsflow";
        var tokenUrl = issuer + "/protocol/openid-connect/token";
        using var browser = new HttpClient();
        var login = new Dictionary<string, string>
        {
            ["grant_type"] = "password", ["client_id"] = "catalog-web",
            ["username"] = "oidc-fixture", ["password"] = password, ["scope"] = "openid"
        };
        var online = await GrantAsync(browser, tokenUrl, login);
        var offline = await GrantAsync(browser, tokenUrl, new(login) { ["scope"] = "openid offline_access" });
        var subject = Guid.Parse(new JsonWebToken(Token(online)).Subject);
        var exchange = new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:token-exchange",
            ["client_id"] = "catalog-api", ["client_secret"] = exchangeSecret,
            ["subject_token"] = Token(online), ["subject_token_type"] = "urn:ietf:params:oauth:token-type:access_token",
            ["audience"] = "identity-profile", ["scope"] = "identity-profile"
        };
        await GrantAsync(browser, tokenUrl, exchange);

        // Verify Support and Order realm audiences + Support Standard Token Exchange on real Keycloak 26.8.2.
        var supportOnline = await GrantAsync(browser, tokenUrl, new(login) { ["client_id"] = "support-web" });
        var supportJwt = new JsonWebToken(Token(supportOnline));
        Assert.Equal(["support-api"], supportJwt.Audiences.ToArray());
        var orderOnline = await GrantAsync(browser, tokenUrl, new(login) { ["client_id"] = "order-web" });
        var orderJwt = new JsonWebToken(Token(orderOnline));
        Assert.Equal(["order-api"], orderJwt.Audiences.ToArray());

        using var supportExchangeClient = new HttpClient();
        var supportExchange = new SupportKeycloakTokenExchange(supportExchangeClient, Options.Create(new SupportKeycloakExchangeOptions
        {
            Authority = new Uri(issuer),
            ClientId = "support-api",
            ClientSecret = supportSecret
        }));
        var exchangedSupportProfile = await supportExchange.ExchangeAsync(Token(supportOnline), default);
        Assert.NotNull(exchangedSupportProfile);
        var profileJwt = new JsonWebToken(exchangedSupportProfile!);
        Assert.Equal(["identity-profile"], profileJwt.Audiences.ToArray());
        Assert.Equal("support-api", profileJwt.GetClaim("azp").Value);

        using var admin = new HttpClient();
        var grant = await GrantAsync(admin, tokenUrl, new()
        {
            ["grant_type"] = "client_credentials", ["client_id"] = workerClient,
            ["client_secret"] = revocationSecret, ["scope"] = "kc-admin-api"
        });
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(grant));
        var userUrl = $"{server}/admin/realms/productsflow/users/{subject:D}";
        Assert.NotEmpty((await admin.GetFromJsonAsync<JsonElement>(userUrl + "/sessions")).EnumerateArray());
        var grants = await admin.GetFromJsonAsync<JsonElement>(userUrl + "/consents");
        var extraGrants = grants.EnumerateArray().SelectMany(client => client.GetProperty("additionalGrants").EnumerateArray());
        var offlineClient = Assert.Single(extraGrants, item => item.GetProperty("key").ValueEquals("Offline Token"))
            .GetProperty("client").GetGuid();
        var offlineUrl = $"{userUrl}/offline-sessions/{offlineClient:D}";
        Assert.NotEmpty((await admin.GetFromJsonAsync<JsonElement>(offlineUrl)).EnumerateArray());

        using var revoker = new KeycloakAccountRevoker(new HttpClient(), new()
        {
            Authority = issuer, RevocationClientId = workerClient, RevocationClientSecret = revocationSecret
        });
        var (beforeProfile, beforeFailure) = await revoker.InspectAsync(issuer, subject, userId, default);
        Assert.Null(beforeFailure);
        Assert.True(beforeProfile!.Enabled);
        var (mismatchProfile, mismatchFailure) = await revoker.InspectAsync(issuer, subject, Guid.NewGuid(), default);
        Assert.Null(mismatchProfile);
        Assert.Equal(KeycloakRevocationFailure.BindingMismatch, mismatchFailure);

        Assert.Null(await revoker.RevokeAsync(issuer, subject, userId, default));
        Assert.Null(await revoker.RevokeAsync(issuer, subject, userId, default));

        var (disabledProfile, disabledFailure) = await revoker.InspectAsync(issuer, subject, userId, default);
        Assert.Null(disabledFailure);
        Assert.False(disabledProfile!.Enabled);
        Assert.False((await admin.GetFromJsonAsync<JsonElement>(userUrl)).GetProperty("enabled").GetBoolean());
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>(userUrl + "/sessions")).EnumerateArray());
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>(offlineUrl)).EnumerateArray());
        await AssertBlockedAsync(browser, tokenUrl, login);
        await AssertBlockedAsync(browser, tokenUrl, Refresh(online));
        await AssertBlockedAsync(browser, tokenUrl, Refresh(offline));
        await AssertBlockedAsync(browser, tokenUrl, exchange);
        Assert.Null(await supportExchange.ExchangeAsync(Token(supportOnline), default));

        // Coordinated reactivation must re-enable the verified account idempotently and restore grants.
        Assert.Null(await revoker.EnableAsync(issuer, subject, userId, default));
        Assert.Null(await revoker.EnableAsync(issuer, subject, userId, default));

        var (restoredProfile, restoredFailure) = await revoker.InspectAsync(issuer, subject, userId, default);
        Assert.Null(restoredFailure);
        Assert.True(restoredProfile!.Enabled);
        Assert.True((await admin.GetFromJsonAsync<JsonElement>(userUrl)).GetProperty("enabled").GetBoolean());
        var restoredOnline = await GrantAsync(browser, tokenUrl, login);
        var restoredOffline = await GrantAsync(browser, tokenUrl, new(login) { ["scope"] = "openid offline_access" });
        await GrantAsync(browser, tokenUrl, Refresh(restoredOnline));
        await GrantAsync(browser, tokenUrl, Refresh(restoredOffline));
        await GrantAsync(browser, tokenUrl, new(exchange) { ["subject_token"] = Token(restoredOnline) });
        var restoredSupport = await GrantAsync(browser, tokenUrl, new(login) { ["client_id"] = "support-web" });
        Assert.NotNull(await supportExchange.ExchangeAsync(Token(restoredSupport), default));
    }

    private static JsonObject PrepareRealm(Guid userId, string password, string revocationSecret,
        string exchangeSecret, string supportSecret)
    {
        var realm = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "Keycloak", "productsflow-realm.json")))!.AsObject();
        // Fixture-only password grant and offline scope establish sessions without a browser.
        realm["sslRequired"] = "none";
        var clients = realm["clients"]!.AsArray().ToDictionary(client => client!["clientId"]!.GetValue<string>(), client => client!);
        clients["catalog-web"]["directAccessGrantsEnabled"] = true;
        clients["catalog-web"]["optionalClientScopes"]!.AsArray().Add("offline_access");
        clients["support-web"]["directAccessGrantsEnabled"] = true;
        clients["order-web"]["directAccessGrantsEnabled"] = true;
        clients["catalog-api"]["secret"] = exchangeSecret;
        clients["support-api"]["secret"] = supportSecret;
        clients["identity-revocation"]["secret"] = revocationSecret;
        realm["clientScopes"]!.AsArray().Add(JsonNode.Parse("""
            {"name":"offline_access","protocol":"openid-connect","attributes":{"include.in.token.scope":"true"}}
            """));
        realm["roles"] = JsonNode.Parse("""{"realm":[{"name":"offline_access"}]}""");
        realm["scopeMappings"] = JsonNode.Parse("""[{"client":"catalog-web","roles":["offline_access"]}]""");
        realm["clientScopeMappings"] = JsonNode.Parse("""
            {"realm-management":[{"client":"identity-revocation","roles":["manage-users"]}]}
            """);
        realm["users"] = JsonNode.Parse("""
            [{"username":"oidc-fixture","enabled":true,"emailVerified":true,"firstName":"OIDC","lastName":"Fixture",
              "email":"oidc-fixture@example.test","realmRoles":["offline_access"]},
             {"username":"service-account-identity-revocation","enabled":true,"serviceAccountClientId":"identity-revocation",
              "clientRoles":{"realm-management":["manage-users"]}}]
            """);
        var user = realm["users"]![0]!;
        user["attributes"] = new JsonObject { ["pf_user_id"] = new JsonArray(userId.ToString("D")) };
        user["credentials"] = new JsonArray(new JsonObject { ["type"] = "password", ["value"] = password });
        return realm;
    }

    private static string Token(JsonElement grant) => grant.GetProperty("access_token").GetString()!;

    private static Dictionary<string, string> Refresh(JsonElement grant) => new()
    {
        ["grant_type"] = "refresh_token", ["client_id"] = "catalog-web", ["refresh_token"] = grant.GetProperty("refresh_token").GetString()!
    };

    private static async Task<JsonElement> GrantAsync(HttpClient client, string url, Dictionary<string, string> parameters)
    {
        using var content = new FormUrlEncodedContent(parameters);
        using var response = await client.PostAsync(url, content);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task AssertBlockedAsync(HttpClient client, string url, Dictionary<string, string> parameters)
    {
        using var content = new FormUrlEncodedContent(parameters);
        using var response = await client.PostAsync(url, content);
        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized });
    }
}
