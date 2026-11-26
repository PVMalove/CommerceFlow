using Npgsql;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Infrastructure.Deactivation;

namespace ProductsFlow.Infrastructure.IntegrationTests;

internal static class IdentityKeycloakRevocationFixture
{
    internal const string Issuer = "https://sso.example.test/prefix/realms/productsflow";

    internal static async Task<Guid> LinkAsync(NpgsqlDataSource source, Guid userId, CancellationToken cancellationToken = default)
    {
        var subject = Guid.NewGuid();
        await using var command = source.CreateCommand("""
            INSERT INTO identity_keycloak_links (user_id, issuer, subject) VALUES (@user_id, @issuer, @subject)
            """);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("issuer", Issuer);
        command.Parameters.AddWithValue("subject", subject);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return subject;
    }

    internal static Task<bool> AcknowledgeAsync(NpgsqlDataSource source, CancellationToken cancellationToken = default) =>
        new KeycloakRevocationJobs(source, new ConfirmedRevoker(), TimeProvider.System).RunOnceAsync(cancellationToken);

    private sealed class ConfirmedRevoker : IKeycloakAccountRevoker
    {
        public Task<KeycloakRevocationFailure?> RevokeAsync(string issuer, Guid subject, Guid userId,
            CancellationToken cancellationToken) => Task.FromResult<KeycloakRevocationFailure?>(null);
    }
}
