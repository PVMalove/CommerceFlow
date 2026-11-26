namespace ProductsFlow.Identity.Host.Api.Authentication;

/// <summary>Константы схем и политик OIDC-аутентификации Identity HTTP API.</summary>
public static class IdentityAuthSchemes
{
    /// <summary>Схема и политика административного API (<c>aud = identity-api</c>).</summary>
    public const string AdminScheme = "IdentityApi";

    /// <summary>Схема и политика межсервисного профиля (<c>aud = identity-profile</c> + доверенный <c>azp</c>).</summary>
    public const string ProfileScheme = "IdentityProfile";
}
