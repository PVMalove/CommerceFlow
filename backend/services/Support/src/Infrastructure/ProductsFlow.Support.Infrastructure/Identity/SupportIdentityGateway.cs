using ProductsFlow.Support.Application.Tickets;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ProductsFlow.Security.Identity.Abstractions;
using ProductsFlow.Support.Application.Identity;

namespace ProductsFlow.Support.Infrastructure.Identity;

internal sealed class SupportIdentityGateway : ISupportIdentity
{
    private readonly HttpClient client;
    private readonly IAccessTokenVerifier verifier;
    private readonly SupportKeycloakTokenExchange? exchange;

    public SupportIdentityGateway(
        HttpClient client,
        IAccessTokenVerifier verifier,
        SupportKeycloakTokenExchange? exchange = null)
    {
        this.client = client;
        this.verifier = verifier;
        this.exchange = exchange;
    }

    public async Task<SupportActor?> ResolveAsync(string? token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 8192 ||
            token.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            return null;
        }

        var verified = await this.verifier.VerifyAsync(token, cancellationToken);
        if (verified.IsFailure)
        {
            return null;
        }

        var profileToken = token;
        if (this.exchange is not null)
        {
            profileToken = await this.exchange.ExchangeAsync(token, cancellationToken);
            if (profileToken is null)
            {
                return null;
            }
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", profileToken);
        using var response = await this.client.SendAsync(request, cancellationToken);

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        var data = document.RootElement;
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("data", out var envelope))
        {
            data = envelope;
        }

        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
            !id.TryGetGuid(out var userId) || userId != verified.Value ||
            !data.TryGetProperty("is_active", out var active) || active.ValueKind != JsonValueKind.True ||
            !data.TryGetProperty("role", out var role) || role.ValueKind != JsonValueKind.String ||
            role.GetString() is not ("admin" or "user"))
        {
            return null;
        }

        return new SupportActor(userId, role.GetString() == "admin");
    }
}
