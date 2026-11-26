using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using ProductsFlow.Security.Identity.Tokens;

namespace ProductsFlow.Identity.Host.Api.Authentication;

/// <summary>
/// Проверяет Bearer access token через <see cref="JwksAccessTokenVerifier"/> с разделением аудиторий
/// и записывает <see cref="IIdentityActorFeature"/> в <see cref="HttpContext.Features"/>.
/// </summary>
public sealed class IdentityBearerHandler(
    IOptionsMonitor<IdentityBearerOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    JwksAccessTokenVerifier verifier) : AuthenticationHandler<IdentityBearerOptions>(options, logger, encoder)
{
    /// <inheritdoc />
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var headers = Request.Headers.Authorization;
        if (headers.Count == 0)
        {
            return AuthenticateResult.NoResult();
        }

        if (headers.Count != 1 || headers[0] is not { } value
            || !value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || value.Length <= 7)
        {
            return AuthenticateResult.Fail("Invalid authorization header.");
        }

        var verified = Options.AuthorizedParties is not null
            ? await verifier.VerifyForAudienceAsync(value[7..], Options.Audience, Options.AuthorizedParties,
                Context.RequestAborted)
            : await verifier.VerifyForAudienceAsync(value[7..], Options.Audience, Options.AuthorizedParty,
                Context.RequestAborted);
        if (verified.IsFailure)
        {
            return AuthenticateResult.Fail("Invalid access token.");
        }

        Context.Features.Set<IIdentityActorFeature>(new IdentityActorFeature(verified.Value));
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, verified.Value.ToString("D"))],
            Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    /// <inheritdoc />
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        return base.HandleChallengeAsync(properties);
    }
}
