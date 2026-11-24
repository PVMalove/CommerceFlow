using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Infrastructure;

namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Проверяет настоящий HTTP-транспорт типизированного Identity-клиента на локальном сервере Kestrel.
/// </summary>
public class HttpIdentityTransportTests
{
    /// <summary>
    /// Проверяет отказ от автоматического перехода по редиректу Identity.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки единственного HTTP-запроса.</returns>
    [Fact]
    public async Task DoesNotFollowRedirectsAsync()
    {
        var calls = 0;
        var redirected = 0;
        await using var server = await ServerAsync(async context =>
        {
            Interlocked.Increment(ref calls);
            if (context.Request.Path == "/api/v1/users/me")
            {
                context.Response.StatusCode = StatusCodes.Status302Found;
                context.Response.Headers.Location = "/unexpected";
                return;
            }

            Interlocked.Increment(ref redirected);
            await context.Response.WriteAsync(
                "{\"id\":\"11111111-1111-1111-1111-111111111111\",\"role\":\"admin\",\"is_active\":true}");
        });
        var services = new ServiceCollection();
        services.AddCatalogIdentityClient(new Uri(server.Urls.Single()));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            { ValidateScopes = true, ValidateOnBuild = true });
        var result = await provider.GetRequiredService<IIdentityGateway>().FetchCurrentUserAsync("test-token");
        Assert.Equal("IDENTITY_UNAVAILABLE", result.Error.Code);
        Assert.Equal(1, calls);
        Assert.Equal(0, redirected);
    }

    /// <summary>
    /// Проверяет отсутствие общей cookie-сессии у клиентов из одного пула обработчиков HTTP.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после запросов двух пользователей.</returns>
    [Fact]
    public async Task DoesNotShareIdentityCookiesBetweenUsersAsync()
    {
        var cookieHeaders = new List<string>();
        var tokens = new List<string>();
        var id = Guid.NewGuid();
        await using var server = await ServerAsync(async context =>
        {
            cookieHeaders.Add(context.Request.Headers.Cookie.ToString());
            tokens.Add(context.Request.Headers.Authorization.ToString());
            context.Response.Headers.SetCookie = "identity-session=must-not-be-reused; Path=/";
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync($"{{\"data\":{{\"id\":\"{id}\",\"role\":\"user\",\"is_active\":true}}}}");
        });
        var services = new ServiceCollection();
        services.AddCatalogIdentityClient(new Uri(server.Urls.Single()));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            { ValidateScopes = true, ValidateOnBuild = true });
        Assert.True((await provider.GetRequiredService<IIdentityGateway>().FetchCurrentUserAsync("first-token"))
            .IsSuccess);
        Assert.True((await provider.GetRequiredService<IIdentityGateway>().FetchCurrentUserAsync("second-token"))
            .IsSuccess);
        Assert.Equal(new[] { "Bearer first-token", "Bearer second-token" }, tokens);
        Assert.Equal(new[] { "", "" }, cookieHeaders);
    }

    /// <summary>
    /// Проверяет совместную DI-регистрацию приложения и HTTP-адаптера с актуальной проверкой администратора.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после изменения активности и субъекта ответа Identity.</returns>
    [Fact]
    public async Task ApplicationAuthorizerUsesCurrentHttpIdentityAndRejectsSubjectMismatchAsync()
    {
        var actor = new CatalogActor(Guid.NewGuid(), "actor-token");
        var subject = actor.Id;
        var active = true;
        await using var server = await ServerAsync(async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                $"{{\"data\":{{\"id\":\"{subject}\",\"role\":\"admin\",\"is_active\":{active.ToString().ToLowerInvariant()}}}}}");
        });
        var services = new ServiceCollection().AddCatalogApplication()
            .AddCatalogInfrastructure("Host=localhost;Database=unused;Username=unused");
        services.AddCatalogIdentityClient(new Uri(server.Urls.Single()));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            { ValidateScopes = true, ValidateOnBuild = true });
        var authorizer = provider.GetRequiredService<ProductAuthorizer>();
        Assert.True((await authorizer.IsAdminAsync(actor)).Value);
        active = false;
        Assert.False((await authorizer.IsAdminAsync(actor)).Value);
        active = true;
        subject = Guid.NewGuid();
        Assert.Equal("PRODUCT_ACCESS_DENIED", (await authorizer.IsAdminAsync(actor)).Error.Code);
    }

    private async Task<WebApplication> ServerAsync(RequestDelegate handler)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var server = builder.Build();
        server.Run(handler);
        try
        {
            await server.StartAsync();
            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }
}
