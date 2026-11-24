using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace ProductsFlow.Security.Identity.Tests;

/// <summary>
/// Создаёт тестовую RSA-пару, публикуя в JWKS только публичные параметры.
/// </summary>
internal sealed class IdentitySigningKey : IDisposable
{
    private readonly RSA rsa = RSA.Create(2048);

    internal string Kid
    {
        get;
    } = Guid.NewGuid().ToString("N");

    internal string Jwks(params IdentitySigningKey[] additional) => JsonSerializer.Serialize(new
    {
        keys = new[] { this }.Concat(additional).Select(key => key.PublicKey()).ToArray()
    });

    internal string Token(DateTimeOffset now, Guid? subject = null, string issuer = "identity-service",
        string? audience = null,
        DateTimeOffset? expires = null, DateTimeOffset? notBefore = null, IEnumerable<Claim>? claims = null,
        string? kid = null, bool includeKid = true, bool includeExpiration = true)
    {
        var credentials = new SigningCredentials(new RsaSecurityKey(this.rsa) { KeyId = kid ?? Kid },
            SecurityAlgorithms.RsaSha256);
        var token = new JwtSecurityToken(issuer, audience,
            claims ?? [new Claim("sub", (subject ?? Guid.NewGuid()).ToString())],
            notBefore?.UtcDateTime, includeExpiration ? (expires ?? now.AddMinutes(5)).UtcDateTime : null, credentials);
        if (!includeKid)
        {
            token.Header.Remove("kid");
        }

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private object PublicKey()
    {
        var parameters = this.rsa.ExportParameters(false);
        return new
        {
            kty = "RSA", kid = Kid, use = "sig", alg = "RS256", n = Base64UrlEncoder.Encode(parameters.Modulus!),
            e = Base64UrlEncoder.Encode(parameters.Exponent!)
        };
    }

    /// <inheritdoc />
    public void Dispose() => this.rsa.Dispose();
}
