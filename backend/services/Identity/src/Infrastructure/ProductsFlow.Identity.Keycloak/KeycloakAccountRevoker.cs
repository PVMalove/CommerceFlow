using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ProductsFlow.Identity.Application.Abstractions;

namespace ProductsFlow.Identity.Keycloak;

/// <summary>
/// Применяет disable, logout, удаление offline-сессий, включение и сверку профиля через Admin REST API одного realm.
/// Поддерживает динамическую ротацию <see cref="KeycloakRevocationOptions"/> через <see cref="IOptionsMonitor{TOptions}"/>.
/// </summary>
public sealed class KeycloakAccountRevoker
    : IKeycloakAccountRevoker, IKeycloakAccountActivator, IKeycloakAccountInspector, IDisposable
{
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 16 };
    private static readonly JsonSerializerOptions SessionListOptions = new() { MaxDepth = 16 };

    private readonly IHttpClientFactory? clientFactory;
    private readonly HttpClient? directClient;
    private readonly IOptionsMonitor<KeycloakRevocationOptions>? optionsMonitor;
    private readonly KeycloakRevocationOptions? fixedOptions;

    /// <summary>
    /// Создаёт экземпляр с поддержкой hot-reload параметров и пула <see cref="IHttpClientFactory"/>.
    /// </summary>
    /// <param name="clientFactory">Фабрика HTTP-клиентов с настроенным Circuit Breaker и <see cref="SocketsHttpHandler"/>.</param>
    /// <param name="optionsMonitor">Динамический монитор параметров Keycloak.</param>
    public KeycloakAccountRevoker(
        IHttpClientFactory clientFactory,
        IOptionsMonitor<KeycloakRevocationOptions> optionsMonitor)
    {
        this.clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        this.optionsMonitor = optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor));
    }

    /// <summary>
    /// Создаёт экземпляр поверх переданного <see cref="HttpClient"/> и фиксированных параметров (для прямых тестов).
    /// </summary>
    /// <param name="client">HTTP-клиент Keycloak.</param>
    /// <param name="options">Фиксированные параметры realm и клиента отзыва.</param>
    public KeycloakAccountRevoker(HttpClient client, KeycloakRevocationOptions options)
    {
        this.directClient = client ?? throw new ArgumentNullException(nameof(client));
        this.fixedOptions = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public async Task<KeycloakRevocationFailure?> RevokeAsync(string issuer, Guid subject, Guid userId,
        CancellationToken cancellationToken)
    {
        if (!TryGetConfiguredOptions(out var currentOptions, out var adminRealm))
        {
            return KeycloakRevocationFailure.AccessDenied;
        }

        if (!string.Equals(issuer, currentOptions.Authority, StringComparison.Ordinal) || subject == Guid.Empty)
        {
            return KeycloakRevocationFailure.BindingMismatch;
        }

        try
        {
            var httpClient = GetClient();
            var (token, tokenFailure) = await AcquireAdminTokenAsync(httpClient, currentOptions, issuer, cancellationToken);
            if (tokenFailure is { } error)
            {
                return error;
            }

            var userUri = $"{adminRealm}/users/{subject:D}";
            var (enabled, profileFailure) =
                await VerifyProfileAsync(httpClient, userUri, subject, userId, token!, cancellationToken);
            if (profileFailure is { } mismatch)
            {
                return mismatch;
            }

            if (enabled)
            {
                using var disabled = await SendAsync(httpClient, HttpMethod.Put, userUri, token!,
                    JsonContent.Create(new { enabled = false }), cancellationToken);
                if (disabled.StatusCode != HttpStatusCode.NoContent)
                {
                    return Failure(disabled.StatusCode);
                }
            }

            // Disable first so a new login cannot create a session between the two steps.
            using var logout = await SendAsync(httpClient, HttpMethod.Post, userUri + "/logout", token!, null, cancellationToken);
            if (logout.StatusCode != HttpStatusCode.NoContent)
            {
                return Failure(logout.StatusCode);
            }

            return await RevokeOfflineSessionsAsync(httpClient, adminRealm, userUri, subject, token!, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
        {
            return KeycloakRevocationFailure.Unavailable;
        }
    }

    /// <inheritdoc />
    public async Task<KeycloakRevocationFailure?> EnableAsync(string issuer, Guid subject, Guid userId,
        CancellationToken cancellationToken)
    {
        if (!TryGetConfiguredOptions(out var currentOptions, out var adminRealm))
        {
            return KeycloakRevocationFailure.AccessDenied;
        }

        if (!string.Equals(issuer, currentOptions.Authority, StringComparison.Ordinal) || subject == Guid.Empty)
        {
            return KeycloakRevocationFailure.BindingMismatch;
        }

        try
        {
            var httpClient = GetClient();
            var (token, tokenFailure) = await AcquireAdminTokenAsync(httpClient, currentOptions, issuer, cancellationToken);
            if (tokenFailure is { } error)
            {
                return error;
            }

            var userUri = $"{adminRealm}/users/{subject:D}";
            var (enabled, profileFailure) =
                await VerifyProfileAsync(httpClient, userUri, subject, userId, token!, cancellationToken);
            if (profileFailure is { } mismatch)
            {
                return mismatch;
            }

            if (!enabled)
            {
                using var activated = await SendAsync(httpClient, HttpMethod.Put, userUri, token!,
                    JsonContent.Create(new { enabled = true }), cancellationToken);
                if (activated.StatusCode != HttpStatusCode.NoContent)
                {
                    return Failure(activated.StatusCode);
                }
            }

            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
        {
            return KeycloakRevocationFailure.Unavailable;
        }
    }

    /// <inheritdoc />
    public async Task<(KeycloakProfileInspection? Profile, KeycloakRevocationFailure? Failure)> InspectAsync(
        string issuer, Guid subject, Guid userId, CancellationToken cancellationToken)
    {
        if (!TryGetConfiguredOptions(out var currentOptions, out var adminRealm))
        {
            return (null, KeycloakRevocationFailure.AccessDenied);
        }

        if (!string.Equals(issuer, currentOptions.Authority, StringComparison.Ordinal) || subject == Guid.Empty)
        {
            return (null, KeycloakRevocationFailure.BindingMismatch);
        }

        try
        {
            var httpClient = GetClient();
            var (token, tokenFailure) = await AcquireAdminTokenAsync(httpClient, currentOptions, issuer, cancellationToken);
            if (tokenFailure is { } error)
            {
                return (null, error);
            }

            var userUri = $"{adminRealm}/users/{subject:D}";
            var (enabled, profileFailure) =
                await VerifyProfileAsync(httpClient, userUri, subject, userId, token!, cancellationToken);
            return profileFailure is { } mismatch
                ? (null, mismatch)
                : (new KeycloakProfileInspection(enabled), null);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
        {
            return (null, KeycloakRevocationFailure.Unavailable);
        }
    }

    private bool TryGetConfiguredOptions(out KeycloakRevocationOptions currentOptions, out string adminRealm)
    {
        currentOptions = this.optionsMonitor?.CurrentValue ?? this.fixedOptions!;
        if (!Inject.IsRealmAuthority(currentOptions.Authority)
            || string.IsNullOrWhiteSpace(currentOptions.RevocationClientId)
            || string.IsNullOrWhiteSpace(currentOptions.RevocationClientSecret))
        {
            adminRealm = string.Empty;
            return false;
        }

        adminRealm = AdminRealm(currentOptions.Authority);
        return true;
    }

    private HttpClient GetClient() =>
        this.clientFactory is not null
            ? this.clientFactory.CreateClient(Inject.HttpClientName)
            : this.directClient!;

    private static async Task<(string? Token, KeycloakRevocationFailure? Failure)> AcquireAdminTokenAsync(
        HttpClient httpClient,
        KeycloakRevocationOptions currentOptions,
        string issuer,
        CancellationToken cancellationToken)
    {
        using var credentials = new FormUrlEncodedContent(
        [
            new("grant_type", "client_credentials"),
            new("client_id", currentOptions.RevocationClientId),
            new("client_secret", currentOptions.RevocationClientSecret),
            new("scope", "kc-admin-api")
        ]);
        using var grant =
            await httpClient.PostAsync(issuer + "/protocol/openid-connect/token", credentials, cancellationToken);
        if (grant.StatusCode != HttpStatusCode.OK)
        {
            return (null, Failure(grant.StatusCode));
        }

        using var grantBody = await ReadAsync(grant, cancellationToken);
        var token = ReadAccessToken(grantBody.RootElement);
        return token is null ? (null, KeycloakRevocationFailure.Unavailable) : (token, null);
    }

    private static async Task<(bool Enabled, KeycloakRevocationFailure? Failure)> VerifyProfileAsync(
        HttpClient httpClient,
        string userUri,
        Guid subject, Guid userId, string token, CancellationToken cancellationToken)
    {
        using var profile = await SendAsync(httpClient, HttpMethod.Get, userUri, token, null, cancellationToken);
        if (profile.StatusCode != HttpStatusCode.OK)
        {
            return (false, profile.StatusCode == HttpStatusCode.NotFound
                ? KeycloakRevocationFailure.BindingMismatch
                : Failure(profile.StatusCode));
        }

        using var body = await ReadAsync(profile, cancellationToken);
        return TryVerifyProfile(body.RootElement, subject, userId, out var enabled)
            ? (enabled, null)
            : (false, KeycloakRevocationFailure.BindingMismatch);
    }

    private static async Task<KeycloakRevocationFailure?> RevokeOfflineSessionsAsync(
        HttpClient httpClient,
        string adminRealm,
        string userUri,
        Guid subject, string token, CancellationToken cancellationToken)
    {
        using var grants = await SendAsync(httpClient, HttpMethod.Get, userUri + "/consents", token, null, cancellationToken);
        if (grants.StatusCode != HttpStatusCode.OK)
        {
            return Failure(grants.StatusCode);
        }

        using var grantsBody = await ReadAsync(grants, cancellationToken);
        var clients = ReadOfflineClients(grantsBody.RootElement);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var clientId in clients)
        {
            using var listed = await SendAsync(httpClient, HttpMethod.Get, $"{userUri}/offline-sessions/{clientId:D}", token,
                null, cancellationToken, HttpCompletionOption.ResponseHeadersRead);
            if (listed.StatusCode != HttpStatusCode.OK)
            {
                return Failure(listed.StatusCode);
            }

            await using var stream = await listed.Content.ReadAsStreamAsync(cancellationToken);
            await foreach (var entry in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(stream,
                               SessionListOptions, cancellationToken))
            {
                var session = ReadOfflineSession(entry, subject);
                if (!removed.Add(session))
                {
                    continue;
                }

                using var deleted = await SendAsync(httpClient, HttpMethod.Delete,
                    $"{adminRealm}/sessions/{session}?isOffline=true",
                    token, null, cancellationToken);
                if (deleted.StatusCode is not (HttpStatusCode.NoContent or HttpStatusCode.NotFound))
                {
                    return Failure(deleted.StatusCode);
                }
            }
        }

        return null;
    }

    private static HashSet<Guid> ReadOfflineClients(JsonElement grants)
    {
        if (grants.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("Expected a list of user grants.");
        }

        var clients = new HashSet<Guid>();
        foreach (var grant in grants.EnumerateArray())
        {
            if (grant.ValueKind != JsonValueKind.Object || !grant.TryGetProperty("additionalGrants", out var extra) ||
                extra.ValueKind != JsonValueKind.Array)
            {
                throw new JsonException("Expected additional grants.");
            }

            foreach (var entry in extra.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("key", out var key) ||
                    key.ValueKind != JsonValueKind.String)
                {
                    throw new JsonException("Expected a grant type.");
                }

                if (key.ValueEquals("Offline Token"))
                {
                    if (!TryGetId(entry, "client", out var clientId))
                    {
                        throw new JsonException("Expected an offline client identifier.");
                    }

                    clients.Add(clientId);
                }
            }
        }

        return clients;
    }

    private static string ReadOfflineSession(JsonElement entry, Guid subject)
    {
        if (!TryGetId(entry, "userId", out var user) || user != subject
                                                     || !entry.TryGetProperty("id", out var id) ||
                                                     id.ValueKind != JsonValueKind.String
                                                     || id.GetString() is not { Length: > 0 and <= 256 } session
                                                     || !IsSessionId(session))
        {
            throw new JsonException("Expected an offline session belonging to the verified subject.");
        }

        return session;
    }

    private static bool IsSessionId(string value)
    {
        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryVerifyProfile(JsonElement profile, Guid subject, Guid userId, out bool enabled)
    {
        enabled = false;
        if (!TryGetId(profile, "id", out var id) || id != subject
                                                 || !profile.TryGetProperty("enabled", out var state) ||
                                                 state.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                                                 || !profile.TryGetProperty("attributes", out var attributes) ||
                                                 attributes.ValueKind != JsonValueKind.Object
                                                 || !attributes.TryGetProperty("pf_user_id", out var binding) ||
                                                 binding.ValueKind != JsonValueKind.Array
                                                 || binding.GetArrayLength() != 1 ||
                                                 binding[0].ValueKind != JsonValueKind.String
                                                 || !binding[0].TryGetGuid(out var boundUser) || boundUser != userId)
        {
            return false;
        }

        enabled = state.GetBoolean();
        return true;
    }

    private static bool TryGetId(JsonElement element, string name, out Guid id)
    {
        id = Guid.Empty;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var field)
                                                         && field.ValueKind == JsonValueKind.String &&
                                                         field.TryGetGuid(out id) && id != Guid.Empty;
    }

    private static string? ReadAccessToken(JsonElement grant) =>
        grant.ValueKind == JsonValueKind.Object
        && grant.TryGetProperty("access_token", out var field) && field.ValueKind == JsonValueKind.String
        && field.GetString() is { Length: > 0 and <= 16 * 1024 } token
        && AuthenticationHeaderValue.TryParse("Bearer " + token, out _)
            ? token
            : null;

    private static async Task<HttpResponseMessage> SendAsync(HttpClient httpClient, HttpMethod method, string uri, string token, HttpContent? content,
        CancellationToken cancellationToken, HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        using var request = new HttpRequestMessage(method, uri) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await httpClient.SendAsync(request, completion, cancellationToken);
    }

    private static async Task<JsonDocument>
        ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken), JsonOptions);

    private static string AdminRealm(string issuer)
    {
        var authority = new Uri(issuer, UriKind.Absolute);
        var realm = authority.AbsolutePath.LastIndexOf("/realms/", StringComparison.Ordinal);
        return authority.GetLeftPart(UriPartial.Authority) + authority.AbsolutePath.Insert(realm, "/admin");
    }

    /// <inheritdoc />
    public void Dispose() => this.directClient?.Dispose();

    private static KeycloakRevocationFailure Failure(HttpStatusCode status) =>
        status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? KeycloakRevocationFailure.AccessDenied
            : KeycloakRevocationFailure.Unavailable;
}
