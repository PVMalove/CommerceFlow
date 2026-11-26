using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Infrastructure.Observability;
using ProductsFlow.Identity.Infrastructure.Reactivation;
using ProductsFlow.Identity.Infrastructure.Reconciliation;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Observability;
using ProductsFlow.Observability.Middleware;
using ProductsFlow.Security.Identity;
using ProductsFlow.Security.Identity.Configuration;

namespace ProductsFlow.Identity.Host.Api;

/// <summary>Административный HTTP API Identity и отдельный OIDC-профиль для Catalog.</summary>
public static class IdentityApi
{
    private const string AdminScheme = "IdentityApi";
    private const string ProfileScheme = "IdentityProfile";

    /// <summary>Регистрирует PostgreSQL и две политики доступа для отдельных OIDC-аудиторий.</summary>
    public static IServiceCollection AddIdentityApi(this IServiceCollection services, IConfiguration configuration,
        bool allowLoopbackHttp = false)
    {
        var database = configuration.GetConnectionString("Identity")
                       ?? throw new InvalidOperationException("ConnectionStrings:Identity is required.");
        var authority = configuration["Keycloak:Authority"] ?? "";
        var audience = configuration["Keycloak:IdentityAudience"] ?? "identity-api";
        var profile = configuration["Keycloak:ProfileAudience"] ?? "identity-profile";
        var catalog = configuration["Keycloak:CatalogAudience"] ?? "catalog-api";
        var support = configuration["Keycloak:SupportAudience"] ?? "support-api";
        var profileParties = ResolveProfileAuthorizedParties(configuration, catalog, support);
        if (string.IsNullOrWhiteSpace(profile) || profileParties.Count == 0
                                               || string.Equals(profile, audience, StringComparison.Ordinal)
                                               || profileParties.Contains(audience)
                                               || profileParties.Contains(profile))
        {
            throw new InvalidOperationException(
                "Identity API, profile and downstream API clients require distinct OIDC audiences.");
        }

        services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        services.AddSingleton<IdentityDeactivationService>();
        services.AddSingleton<IdentityDeactivationOperations>();
        services.AddSingleton<IdentityReactivationService>();
        services.AddSingleton<IdentityReactivationOperations>();
        services.AddSingleton<IdentityKeycloakLinkService>();
        services.AddSingleton<IdentityKeycloakReconciliationService>();
        services.AddKeycloakTokenVerification(authority, audience, allowLoopbackHttp);
        services.AddProductsFlowWebObservability(
            configuration,
            serviceName: "identity-api",
            meterNames: [IdentityLifecycleTelemetry.MeterName],
            activitySourceNames: [IdentityLifecycleTelemetry.ActivitySourceName]);
        services.AddSingleton<IdentitySloMetricsSampler>();
        services.AddHostedService(provider => provider.GetRequiredService<IdentitySloMetricsSampler>());
        services.AddAuthentication()
            .AddScheme<IdentityBearerOptions, IdentityBearerHandler>(AdminScheme,
                options => options.Audience = audience)
            .AddScheme<IdentityBearerOptions, IdentityBearerHandler>(ProfileScheme, options =>
            {
                options.Audience = profile;
                options.AuthorizedParties = profileParties;
            });
        services.AddAuthorizationBuilder()
            .AddPolicy(AdminScheme, policy => policy.AddAuthenticationSchemes(AdminScheme).RequireAuthenticatedUser())
            .AddPolicy(ProfileScheme,
                policy => policy.AddAuthenticationSchemes(ProfileScheme).RequireAuthenticatedUser());
        services.AddProblemDetails();
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
        return services;
    }

    /// <summary>Подключает команды, статус операции и минимальный профиль без пароля или email.</summary>
    public static WebApplication MapIdentityApi(this WebApplication app)
    {
        app.UseMiddleware<RequestContextMiddleware>();
        app.UseExceptionHandler();
        app.UseAuthentication();
        app.UseAuthorization();

        var users = app.MapGroup("/api/v1/users");
        users.MapPatch("/{userId:guid}/deactivate", static async (
            Guid userId, ClaimsPrincipal principal, HttpContext context, IdentityDeactivationService deactivation,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var request = await deactivation.RequestAsync(userId, Actor(principal), cancellationToken);
            if (request.IsFailure)
            {
                return Fail(request.Error);
            }

            var location = $"/api/v1/users/{userId:D}/deactivation-operations/{request.Value:D}";
            return Results.Accepted(location, new ApiResponse<object>(new
            {
                OperationId = request.Value, UserId = userId, Status = "pending"
            }));
        }).RequireAuthorization(AdminScheme);

        users.MapGet("/{userId:guid}/deactivation-operations/{operationId:guid}", static async (
            Guid userId, Guid operationId, ClaimsPrincipal principal, HttpContext context,
            IdentityDeactivationOperations operations, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var status = await operations.ReadAsync(Actor(principal), userId, operationId, cancellationToken);
            if (status.IsFailure)
            {
                return Fail(status.Error);
            }

            var operation = status.Value;
            return Results.Ok(new ApiResponse<object>(new
            {
                OperationId = operation.Id, operation.UserId,
                Status = operation.CompletedAt.HasValue ? "completed" : "pending",
                operation.RequestedAt, operation.CompletedAt, operation.CatalogCommittedAt,
                operation.KeycloakRevokedAt, operation.KeycloakFailure
            }));
        }).RequireAuthorization(AdminScheme);

        users.MapPatch("/{userId:guid}/activate", static async (
            Guid userId, ClaimsPrincipal principal, HttpContext context, IdentityReactivationService reactivation,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var request = await reactivation.RequestAsync(userId, Actor(principal), cancellationToken);
            if (request.IsFailure)
            {
                return Fail(request.Error);
            }

            var location = $"/api/v1/users/{userId:D}/reactivation-operations/{request.Value:D}";
            return Results.Accepted(location, new ApiResponse<object>(new
            {
                OperationId = request.Value, UserId = userId, Status = "pending"
            }));
        }).RequireAuthorization(AdminScheme);

        users.MapGet("/{userId:guid}/reactivation-operations/{operationId:guid}", static async (
            Guid userId, Guid operationId, ClaimsPrincipal principal, HttpContext context,
            IdentityReactivationOperations operations, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var status = await operations.ReadAsync(Actor(principal), userId, operationId, cancellationToken);
            if (status.IsFailure)
            {
                return Fail(status.Error);
            }

            var operation = status.Value;
            return Results.Ok(new ApiResponse<object>(new
            {
                OperationId = operation.Id, operation.UserId,
                Status = operation.CompletedAt.HasValue ? "completed" : "pending",
                operation.RequestedAt, operation.CompletedAt, operation.KeycloakEnabledAt,
                operation.KeycloakFailure
            }));
        }).RequireAuthorization(AdminScheme);

        users.MapPut("/{userId:guid}/keycloak-link", static async (
            Guid userId, ProvisionKeycloakLinkRequest body, ClaimsPrincipal principal, HttpContext context,
            IdentityKeycloakLinkService links, IOptions<IdentityTokenOptions> tokenOptions,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var provisioned = await links.ProvisionAsync(userId, body.Issuer ?? "", body.Subject,
                Actor(principal), tokenOptions.Value.Issuer, cancellationToken);
            if (provisioned.IsFailure)
            {
                return Fail(provisioned.Error);
            }

            var result = provisioned.Value;
            var payload = new ApiResponse<object>(new
            {
                result.Link.UserId, result.Link.Issuer, result.Link.Subject,
                result.Link.CreatedAt, result.Link.VerifiedAt, result.ReconciliationId
            });
            return result.Created
                ? Results.Created($"/api/v1/users/{userId:D}/keycloak-link", payload)
                : Results.Ok(payload);
        }).RequireAuthorization(AdminScheme);

        users.MapGet("/{userId:guid}/keycloak-link", static async (
            Guid userId, ClaimsPrincipal principal, HttpContext context,
            IdentityKeycloakLinkService links, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var link = await links.ReadAsync(Actor(principal), userId, cancellationToken);
            if (link.IsFailure)
            {
                return Fail(link.Error);
            }

            return Results.Ok(new ApiResponse<object>(new
            {
                link.Value.UserId, link.Value.Issuer, link.Value.Subject,
                link.Value.CreatedAt, link.Value.VerifiedAt
            }));
        }).RequireAuthorization(AdminScheme);

        users.MapPost("/{userId:guid}/keycloak-reconciliations", static async (
            Guid userId, ClaimsPrincipal principal, HttpContext context,
            IdentityKeycloakReconciliationService reconciliations, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var request = await reconciliations.RequestAsync(userId, Actor(principal), cancellationToken);
            if (request.IsFailure)
            {
                return Fail(request.Error);
            }

            var location = $"/api/v1/users/{userId:D}/keycloak-reconciliations/{request.Value:D}";
            return Results.Accepted(location, new ApiResponse<object>(new
            {
                ReconciliationId = request.Value, UserId = userId, Status = "pending"
            }));
        }).RequireAuthorization(AdminScheme);

        users.MapGet("/{userId:guid}/keycloak-reconciliations/{reconciliationId:guid}", static async (
            Guid userId, Guid reconciliationId, ClaimsPrincipal principal, HttpContext context,
            IdentityKeycloakReconciliationService reconciliations, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var status = await reconciliations.ReadAsync(Actor(principal), userId, reconciliationId, cancellationToken);
            if (status.IsFailure)
            {
                return Fail(status.Error);
            }

            var rec = status.Value;
            return Results.Ok(new ApiResponse<object>(new
            {
                ReconciliationId = rec.Id, rec.UserId,
                Status = rec.CompletedAt.HasValue ? "completed" : "pending",
                rec.Outcome, rec.KeycloakFailure, rec.RequestedAt, rec.CompletedAt
            }));
        }).RequireAuthorization(AdminScheme);

        app.MapPost("/api/v1/keycloak/reconciliations/historical-deactivations", static async (
            int? limit, ClaimsPrincipal principal, HttpContext context,
            IdentityKeycloakReconciliationService reconciliations, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var batch = await reconciliations.EnqueueHistoricalDeactivationsAsync(
                Actor(principal), limit ?? 100, cancellationToken);
            if (batch.IsFailure)
            {
                return Fail(batch.Error);
            }

            return Results.Accepted(value: new ApiResponse<object>(new
            {
                batch.Value.EnqueuedCount, batch.Value.ReconciliationIds
            }));
        }).RequireAuthorization(AdminScheme);

        users.MapGet("/me", static async (ClaimsPrincipal principal, HttpContext context,
            NpgsqlDataSource source, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var id = Actor(principal);
            await using var command = source.CreateCommand("""
                                                           SELECT role, is_active FROM users WHERE id = @id AND NOT is_deleted
                                                           """);
            command.Parameters.AddWithValue("id", id);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return Results.NotFound();
            }

            return Results.Ok(new ApiResponse<object>(new
                { Id = id, Role = reader.GetString(0), IsActive = reader.GetBoolean(1) }));
        }).RequireAuthorization(ProfileScheme);

        app.MapGet("/health/live", static () => Results.Ok()).AllowAnonymous();
        app.MapGet("/health/ready", static async (NpgsqlDataSource source, CancellationToken cancellationToken) =>
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                await using var command = source.CreateCommand("SELECT 1");
                command.CommandTimeout = 2;
                await command.ExecuteScalarAsync(timeout.Token);
                return Results.Ok(new { status = "ready" });
            }
            catch
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }).AllowAnonymous();
        app.MapProductsFlowMetrics();
        return app;
    }

    private static Guid Actor(ClaimsPrincipal principal) =>
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static IResult Fail(DomainError error) =>
        Results.Json(ApiErrors.FromDomain(error), statusCode: ApiErrors.StatusCode(error.Type));

    private static HashSet<string> ResolveProfileAuthorizedParties(IConfiguration configuration,
        string catalog, string support)
    {
        var configured = configuration["Keycloak:ProfileAuthorizedParties"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToHashSet(StringComparer.Ordinal);
        }

        var result = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(catalog))
        {
            result.Add(catalog);
        }

        if (!string.IsNullOrWhiteSpace(support))
        {
            result.Add(support);
        }

        return result;
    }

    private sealed record ProvisionKeycloakLinkRequest(string? Issuer, Guid Subject);
}
