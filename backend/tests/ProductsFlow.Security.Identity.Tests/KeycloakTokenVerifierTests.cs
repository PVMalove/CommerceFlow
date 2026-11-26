using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Security.Identity.Abstractions;
using ProductsFlow.Security.Identity.Tokens;

namespace ProductsFlow.Security.Identity.Tests;

/// <summary>Проверяет OIDC discovery и общую политику локальной валидации Keycloak.</summary>
public sealed class KeycloakTokenVerifierTests
{
    private const string Issuer = "https://sso.example.test/realms/productsflow";
    private const string Certificates = Issuer + "/protocol/openid-connect/certs";

    /// <summary>Кэширует JWKS, обновляет их при ротации и проверяет срок и привязку access token.</summary>
    [Fact]
    public async Task ValidatesBoundAccessTokenAndReloadsNewKeyAsync()
    {
        using var key = new IdentitySigningKey();
        using var rotated = new IdentitySigningKey();
        using var transport = new OidcTransport { Jwks = key.Jwks() };
        await using var services = Services(transport);
        var verifier = services.GetRequiredService<IAccessTokenVerifier>();
        var clock = services.GetRequiredService<IdentityTestClock>();
        var userId = Guid.NewGuid();

        var valid = KeycloakToken(key, clock.Now, userId);
        Assert.Equal(userId, (await verifier.VerifyAsync(valid)).Value);
        Assert.Equal(userId, (await verifier.VerifyAsync(valid)).Value);
        Assert.Equal(1, transport.MetadataReads);
        Assert.Equal(1, transport.JwksReads);

        Assert.True((await verifier.VerifyAsync(KeycloakToken(key, clock.Now, userId, expires: clock.Now))).IsFailure);
        Assert.True(
            (await verifier.VerifyAsync(KeycloakToken(key, clock.Now, userId, notBefore: clock.Now.AddSeconds(1))))
            .IsFailure);
        Assert.True((await verifier.VerifyAsync(KeycloakToken(key, clock.Now, userId, extraBinding: Guid.NewGuid())))
            .IsFailure);

        transport.Jwks = rotated.Jwks();
        Assert.Equal(userId, (await verifier.VerifyAsync(KeycloakToken(rotated, clock.Now, userId))).Value);
        Assert.Equal(2, transport.MetadataReads);
        Assert.Equal(2, transport.JwksReads);
    }

    /// <summary>Проверяет белый список доверенных клиентов (azp) для токена профиля и закрывается при пустом списке.</summary>
    [Fact]
    public async Task EnforcesAuthorizedPartyAllowlistForProfileTokensAsync()
    {
        using var key = new IdentitySigningKey();
        using var transport = new OidcTransport { Jwks = key.Jwks() };
        await using var services = Services(transport);
        var verifier = services.GetRequiredService<JwksAccessTokenVerifier>();
        var clock = services.GetRequiredService<IdentityTestClock>();
        var userId = Guid.NewGuid();
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "catalog-api", "support-api" };

        var catalogExchanged = KeycloakToken(key, clock.Now, userId, audience: "identity-profile", azp: "catalog-api");
        var supportExchanged = KeycloakToken(key, clock.Now, userId, audience: "identity-profile", azp: "support-api");
        var foreignClient = KeycloakToken(key, clock.Now, userId, audience: "identity-profile", azp: "order-api");

        Assert.Equal(userId,
            (await verifier.VerifyForAudienceAsync(catalogExchanged, "identity-profile", allowed)).Value);
        Assert.Equal(userId,
            (await verifier.VerifyForAudienceAsync(supportExchanged, "identity-profile", allowed)).Value);
        Assert.True((await verifier.VerifyForAudienceAsync(foreignClient, "identity-profile", allowed)).IsFailure);
        Assert.True((await verifier.VerifyForAudienceAsync(catalogExchanged, "identity-profile",
            new HashSet<string>(StringComparer.Ordinal))).IsFailure);
    }

    /// <summary>Отклоняет выход с заданного адреса и ограничивает число повторов discovery после ошибки.</summary>
    [Fact]
    public async Task RejectsUnexpectedDiscoveryIssuerOrJwksDestinationAsync()
    {
        using var key = new IdentitySigningKey();
        foreach (var metadata in new[]
                 {
                     (Issuer + "-other", Certificates),
                     (Issuer, "https://elsewhere.example.test/keys"),
                     (Issuer, Issuer + "/some-other-path")
                 })
        {
            using var transport = new OidcTransport
                { MetadataIssuer = metadata.Item1, JwksUri = metadata.Item2, Jwks = key.Jwks() };
            await using var services = Services(transport);
            var verifier = services.GetRequiredService<IAccessTokenVerifier>();
            var token = KeycloakToken(key, services.GetRequiredService<IdentityTestClock>().Now, Guid.NewGuid());
            Assert.True((await verifier.VerifyAsync(token)).IsFailure);
            Assert.True((await verifier.VerifyAsync(token)).IsFailure);
            Assert.Equal(1, transport.MetadataReads);
            Assert.Equal(0, transport.JwksReads);
        }
    }

    private static ServiceProvider Services(OidcTransport transport)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IdentityTestClock>();
        services.AddSingleton<TimeProvider>(provider => provider.GetRequiredService<IdentityTestClock>());
        services.AddKeycloakTokenVerification(Issuer, "catalog-api");
        services.AddHttpClient("IdentityJwks").ConfigurePrimaryHttpMessageHandler(() => transport);
        return services.BuildServiceProvider();
    }

    private static string KeycloakToken(IdentitySigningKey key, DateTimeOffset now, Guid userId,
        DateTimeOffset? expires = null, DateTimeOffset? notBefore = null, Guid? extraBinding = null,
        string audience = "catalog-api", string azp = "catalog-web")
    {
        var claims = new List<Claim>
        {
            new("sub", Guid.NewGuid().ToString("D")),
            new("typ", "Bearer"),
            new("azp", azp),
            new("jti", Guid.NewGuid().ToString("D")),
            new("iat", now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
                ClaimValueTypes.Integer64),
            new("pf_user_id", userId.ToString("D"))
        };
        if (extraBinding is { } id)
        {
            claims.Add(new Claim("pf_user_id", id.ToString("D")));
        }

        return key.Token(now, issuer: Issuer, audience: audience, expires: expires, notBefore: notBefore,
            claims: claims);
    }

    private sealed class OidcTransport : HttpMessageHandler
    {
        internal string MetadataIssuer
        {
            get;
            init;
        } = Issuer;

        internal string JwksUri
        {
            get;
            init;
        } = Certificates;

        internal string Jwks
        {
            get;
            set;
        } = "";

        internal int MetadataReads
        {
            get;
            private set;
        }

        internal int JwksReads
        {
            get;
            private set;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string body;
            if (request.RequestUri!.AbsoluteUri == Issuer + "/.well-known/openid-configuration")
            {
                MetadataReads++;
                body = JsonSerializer.Serialize(new { issuer = MetadataIssuer, jwks_uri = JwksUri });
            }
            else
            {
                Assert.Equal(Certificates, request.RequestUri.AbsoluteUri);
                JwksReads++;
                body = Jwks;
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
