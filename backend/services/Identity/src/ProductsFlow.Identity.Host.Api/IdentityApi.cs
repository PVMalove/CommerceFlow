using System.Security.Claims;
using System.Text.Json;
using Npgsql;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Http;
using ProductsFlow.Security.Identity;

namespace ProductsFlow.Identity.Api;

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
        if (string.IsNullOrWhiteSpace(profile) || string.IsNullOrWhiteSpace(catalog)
            || string.Equals(profile, audience, StringComparison.Ordinal)
            || string.Equals(catalog, audience, StringComparison.Ordinal)
            || string.Equals(profile, catalog, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Identity API, profile and Catalog require distinct OIDC audiences.");
        }

        services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        services.AddSingleton<IdentityDeactivationService>();
        services.AddSingleton<IdentityDeactivationOperations>();
        services.AddKeycloakTokenVerification(authority, audience, allowLoopbackHttp);
        services.AddAuthentication()
            .AddScheme<IdentityBearerOptions, IdentityBearerHandler>(AdminScheme, options => options.Audience = audience)
            .AddScheme<IdentityBearerOptions, IdentityBearerHandler>(ProfileScheme, options =>
            {
                options.Audience = profile;
                options.AuthorizedParty = catalog;
            });
        services.AddAuthorizationBuilder()
            .AddPolicy(AdminScheme, policy => policy.AddAuthenticationSchemes(AdminScheme).RequireAuthenticatedUser())
            .AddPolicy(ProfileScheme, policy => policy.AddAuthenticationSchemes(ProfileScheme).RequireAuthenticatedUser());
        services.AddProblemDetails();
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
        return services;
    }

    /// <summary>Подключает команды, статус операции и минимальный профиль без пароля или email.</summary>
    public static WebApplication MapIdentityApi(this WebApplication app)
    {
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

            return Results.Ok(new ApiResponse<object>(new { Id = id, Role = reader.GetString(0), IsActive = reader.GetBoolean(1) }));
        }).RequireAuthorization(ProfileScheme);

        app.MapGet("/health/live", static () => Results.Ok()).AllowAnonymous();
        return app;
    }

    private static Guid Actor(ClaimsPrincipal principal) => Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static IResult Fail(DomainError error) =>
        Results.Json(ApiErrors.FromDomain(error), statusCode: ApiErrors.StatusCode(error.Type));
}
