using System.Net;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using ProductsFlow.Catalog.Api;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.TestSupport.Containers;
using Testcontainers.PostgreSql;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Поднимает Catalog API, PostgreSQL и HTTP Identity с настоящими тестовыми RSA-подписями.
/// </summary>
internal sealed class CatalogApiTestHost : IAsyncDisposable
{
    private readonly PostgreSqlContainer postgres = TestInfrastructure.PostgreSql();
    private readonly RSA signing = RSA.Create(2048);
    private readonly string kid = Guid.NewGuid().ToString("N");
    private WebApplication? identity;
    private WebApplication? catalog;
    private int jwksCalls;
    private long ownerVersion;

    internal ConcurrentDictionary<Guid, (string Role, bool Active)> Users { get; } = new();
    internal bool IdentityUnavailable { get; set; }
    internal Uri GrpcAddress => new(this.catalog!.Urls.Last());
    internal string ConnectionString => this.postgres.GetConnectionString();
    internal Guid TenantId { get; } = Guid.NewGuid();
    internal int JwksCalls => Volatile.Read(ref this.jwksCalls);

    internal async Task StartAsync()
    {
        await this.postgres.StartAsync();
        await using (var context = new CatalogDbContext(new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql(this.postgres.GetConnectionString()).Options))
        {
            await context.Database.MigrateAsync();
        }
        var identityBuilder = WebApplication.CreateSlimBuilder();
        identityBuilder.Logging.ClearProviders();
        identityBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        this.identity = identityBuilder.Build();
        this.identity.MapGet("/.well-known/jwks.json", () =>
        {
            Interlocked.Increment(ref this.jwksCalls);
            var parameters = this.signing.ExportParameters(false);
            return Results.Json(new { keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = this.kid,
                n = Base64UrlEncoder.Encode(parameters.Modulus!), e = Base64UrlEncoder.Encode(parameters.Exponent!) } } });
        });
        this.identity.MapGet("/api/v1/users/me", (HttpContext context) =>
        {
            if (IdentityUnavailable) { return Results.StatusCode(503); }
            if (!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var header)
                || header.Parameter is not { } raw) { return Results.StatusCode(401); }
            var token = new JwtSecurityTokenHandler().ReadJwtToken(raw);
            if (!Guid.TryParse(token.Subject, out var id) || !Users.TryGetValue(id, out var user)) { return Results.StatusCode(404); }
            return Results.Json(new { data = new { id, role = user.Role, is_active = user.Active } });
        });
        await this.identity.StartAsync();
        var catalogBuilder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing", ApplicationName = typeof(CatalogApiExtensions).Assembly.GetName().Name
        });
        catalogBuilder.Logging.ClearProviders();
        catalogBuilder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0, listener => listener.Protocols = HttpProtocols.Http1);
            options.Listen(IPAddress.Loopback, 0, listener => listener.Protocols = HttpProtocols.Http2);
        });
        catalogBuilder.Services.AddCatalogHttpApi(this.postgres.GetConnectionString(), new Uri(this.identity.Urls.Single()));
        this.catalog = catalogBuilder.Build();
        this.catalog.MapCatalogHttpApi();
        await this.catalog.StartAsync();
    }

    internal HttpClient Client(Guid? tenant = null)
    {
        var client = new HttpClient { BaseAddress = new Uri(this.catalog!.Urls.First()) };
        client.DefaultRequestHeaders.Add("X-Catalog-Tenant", (tenant ?? TenantId).ToString("D"));
        return client;
    }

    internal async Task GrantAsync(Guid user, Guid? tenant = null)
    {
        await using var context = new CatalogDbContext(
            new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql(ConnectionString).Options);
        context.TenantMemberships.Add(new CatalogTenantMembership { TenantId = tenant ?? TenantId, UserId = user });
        await context.SaveChangesAsync();
    }

    internal ICatalogTenantStore TenantStore => this.catalog!.Services.GetRequiredService<ICatalogTenantStore>();


    internal string Token(Guid subject, string issuer = "identity-service", string? audience = null, bool expired = false)
    {
        var token = new JwtSecurityToken(issuer, audience,
            [new Claim("sub", subject.ToString()), new Claim("role", "admin")], null,
            DateTime.UtcNow.AddMinutes(expired ? -1 : 5),
            new SigningCredentials(new RsaSecurityKey(this.signing) { KeyId = this.kid }, SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    internal async Task ProjectOwnerAsync(Guid owner, bool active)
    {
        await using var unit = await TenantStore.BeginTenantAsync(TenantId, null, null, CancellationToken.None);
        await unit.Owners.ApplyAsync(owner, null, active, Interlocked.Increment(ref this.ownerVersion));
        await unit.CommitAsync();
    }

    /// <summary>
    /// Останавливает оба HTTP-хоста, затем освобождает контейнер и тестовый закрытый ключ.
    /// </summary>
    /// <returns>Задача <see cref="ValueTask"/>, которая завершается после освобождения тестовой инфраструктуры.</returns>
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (this.catalog is not null) { await this.catalog.StopAsync(); await this.catalog.DisposeAsync(); }
            if (this.identity is not null) { await this.identity.StopAsync(); await this.identity.DisposeAsync(); }
        }
        finally
        {
            await this.postgres.DisposeAsync();
            this.signing.Dispose();
        }
    }
}
