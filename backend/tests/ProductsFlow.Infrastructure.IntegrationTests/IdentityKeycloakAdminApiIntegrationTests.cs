using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotNet.Testcontainers.Builders;
using Microsoft.IdentityModel.JsonWebTokens;
using ProductsFlow.Identity.Infrastructure.Keycloak;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>Проверяет Admin REST, отзыв сессий и запрет выдачи токенов на реальном Keycloak.</summary>
public sealed class IdentityKeycloakAdminApiIntegrationTests
{
    /// <summary>Два запуска отзыва удаляют оба вида сессий и закрывают ранее доступные способы выдачи токена.</summary>
    [Fact]
    public async Task RepeatedRevocationBlocksLoginRefreshAndExchangeAsync()
    {
        const int containerPort = 8080;
        const string workerClient = "identity-revocation";
        var userId = Guid.NewGuid();
        var password = Guid.NewGuid().ToString("N");
        var revocationSecret = Guid.NewGuid().ToString("N");
        var exchangeSecret = Guid.NewGuid().ToString("N");
        var realm = PrepareRealm(userId, password, revocationSecret, exchangeSecret);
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
        Assert.Null(await revoker.RevokeAsync(issuer, subject, userId, default));
        Assert.Null(await revoker.RevokeAsync(issuer, subject, userId, default));

        Assert.False((await admin.GetFromJsonAsync<JsonElement>(userUrl)).GetProperty("enabled").GetBoolean());
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>(userUrl + "/sessions")).EnumerateArray());
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>(offlineUrl)).EnumerateArray());
        await AssertBlockedAsync(browser, tokenUrl, login);
        await AssertBlockedAsync(browser, tokenUrl, Refresh(online));
        await AssertBlockedAsync(browser, tokenUrl, Refresh(offline));
        await AssertBlockedAsync(browser, tokenUrl, exchange);
    }

    private static JsonObject PrepareRealm(Guid userId, string password, string revocationSecret, string exchangeSecret)
    {
        var realm = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "Keycloak", "productsflow-realm.json")))!.AsObject();
        // Fixture-only password grant and offline scope establish sessions without a browser.
        realm["sslRequired"] = "none";
        var clients = realm["clients"]!.AsArray().ToDictionary(client => client!["clientId"]!.GetValue<string>(), client => client!);
        clients["catalog-web"]["directAccessGrantsEnabled"] = true;
        clients["catalog-web"]["optionalClientScopes"]!.AsArray().Add("offline_access");
        clients["catalog-api"]["secret"] = exchangeSecret;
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
