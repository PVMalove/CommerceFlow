using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Infrastructure;

namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Проверяет wire-контракт Identity, классификацию отказов и изоляцию параллельных bearer-токенов через DI.
/// </summary>
public class HttpIdentityGatewayTests
{
    /// <summary>
    /// Проверяет оба формата Python-ответа и отсутствие кэша полномочий между вызовами.
    /// </summary>
    /// <param name="wrapped">Признак JSON-конверта с полем <c>data</c>.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки двух ответов Identity.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadsPythonContractAndRefreshesActivityAsync(bool wrapped)
    {
        await using var services = Services();
        var handler = services.GetRequiredService<StubIdentityHttpHandler>();
        var id = Guid.NewGuid();
        var active = true;
        var calls = 0;
        handler.RespondAsync = (request, _) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://identity.example/api/v1/users/me", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal("test-token", request.Headers.Authorization.Parameter);
            var user =
                $"{{\"id\":\"{id}\",\"role\":\"admin\",\"is_active\":{active.ToString().ToLowerInvariant()},\"email\":\"unused@example.test\"}}";
            return Task.FromResult(Json(wrapped ? $"{{\"data\":{user}}}" : user));
        };
        var gateway = services.GetRequiredService<IIdentityGateway>();
        var first = (await gateway.FetchCurrentUserAsync("test-token")).Value;
        Assert.Equal(id, first.Id);
        Assert.Equal("admin", first.Role);
        Assert.True(first.IsActive);
        active = false;
        Assert.False((await gateway.FetchCurrentUserAsync("test-token")).Value.IsActive);
        Assert.Equal(2, calls);
    }

    /// <summary>
    /// Проверяет соответствие статусов именованным ошибкам без передачи тела ответа в описание отказа.
    /// </summary>
    /// <param name="status">HTTP-статус Identity.</param>
    /// <param name="expectedCode">Ожидаемый код прикладного отказа.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки отказа.</returns>
    [Theory]
    [InlineData(401, "PRODUCT_ACCESS_DENIED")]
    [InlineData(403, "PRODUCT_ACCESS_DENIED")]
    [InlineData(404, "PRODUCT_ACCESS_DENIED")]
    [InlineData(400, "IDENTITY_UNAVAILABLE")]
    [InlineData(429, "IDENTITY_UNAVAILABLE")]
    [InlineData(500, "IDENTITY_UNAVAILABLE")]
    [InlineData(503, "IDENTITY_UNAVAILABLE")]
    [InlineData(302, "IDENTITY_UNAVAILABLE")]
    public async Task MapsHttpFailuresWithoutLeakingResponseAsync(int status, string expectedCode)
    {
        await using var services = Services();
        services.GetRequiredService<StubIdentityHttpHandler>().RespondAsync = (_, _) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
                { Content = new StringContent("secret-response-content") });
        var error = (await services.GetRequiredService<IIdentityGateway>().FetchCurrentUserAsync("secret-token")).Error;
        Assert.Equal(expectedCode, error.Code);
        Assert.DoesNotContain("secret", error.ToString());
    }

    /// <summary>
    /// Проверяет отказ при повреждённом JSON, отсутствующих полях и некорректных типах полномочий.
    /// </summary>
    /// <param name="body">Некорректное тело ответа Identity.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки структурированного отказа.</returns>
    [Theory]
    [InlineData("")]
    [InlineData("not-json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":[]}")]
    [InlineData("{\"id\":\"invalid\",\"role\":\"admin\",\"is_active\":true}")]
    [InlineData("{\"id\":\"00000000-0000-0000-0000-000000000000\",\"role\":\"admin\",\"is_active\":true}")]
    [InlineData("{\"id\":42,\"role\":\"admin\",\"is_active\":true}")]
    [InlineData("{\"id\":\"11111111-1111-1111-1111-111111111111\",\"role\":true,\"is_active\":true}")]
    [InlineData("{\"id\":\"11111111-1111-1111-1111-111111111111\",\"role\":\"unknown\",\"is_active\":true}")]
    [InlineData("{\"id\":\"11111111-1111-1111-1111-111111111111\",\"role\":\"admin\",\"is_active\":\"false\"}")]
    [InlineData("{\"id\":\"11111111-1111-1111-1111-111111111111\",\"role\":\"admin\"}")]
    public async Task RejectsMalformedIdentityResponsesAsync(string body)
    {
        await using var services = Services();
        services.GetRequiredService<StubIdentityHttpHandler>().RespondAsync = (_, _) => Task.FromResult(Json(body));
        Assert.Equal("IDENTITY_UNAVAILABLE",
            (await services.GetRequiredService<IIdentityGateway>().FetchCurrentUserAsync("token")).Error.Code);
    }

    /// <summary>
    /// Проверяет, что некорректный токен не достигает HTTP-транспорта.
    /// </summary>
    /// <param name="token">Пустой токен или токен с недопустимыми разделителями.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после локального отказа.</returns>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("first second")]
    [InlineData("first\r\nsecond")]
    public async Task RejectsInvalidTokenBeforeSendingAsync(string token)
    {
        await using var services = Services();
        // Неконфигурированный транспорт выбрасывает исключение, если до него дойдёт запрос.
        Assert.Equal("PRODUCT_ACCESS_DENIED",
            (await services.GetRequiredService<IIdentityGateway>().FetchCurrentUserAsync(token)).Error.Code);
    }

    /// <summary>
    /// Проверяет изоляцию заголовков двух запросов, одновременно ожидающих ответа на одном клиенте.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после обоих запросов.</returns>
    [Fact]
    public async Task KeepsConcurrentTokensOnIndividualRequestsAsync()
    {
        await using var services = Services();
        var seen = new ConcurrentDictionary<string, Guid>();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        services.GetRequiredService<StubIdentityHttpHandler>().RespondAsync = async (request, ct) =>
        {
            var token = request.Headers.Authorization!.Parameter!;
            var id = Guid.NewGuid();
            seen[token] = id;
            if (Interlocked.Increment(ref count) == 2)
            {
                reached.TrySetResult();
            }

            await reached.Task.WaitAsync(ct);
            Assert.Equal(token, request.Headers.Authorization.Parameter);
            return Json($"{{\"id\":\"{id}\",\"role\":\"user\",\"is_active\":true}}");
        };
        var gateway = services.GetRequiredService<IIdentityGateway>();
        var first = gateway.FetchCurrentUserAsync("first-token");
        var second = gateway.FetchCurrentUserAsync("second-token");
        var results = await Task.WhenAll(first, second);
        Assert.Equal(seen["first-token"], results[0].Value.Id);
        Assert.Equal(seen["second-token"], results[1].Value.Id);
    }

    /// <summary>
    /// Проверяет, что таймаут тела и сетевой сбой возвращают ошибку, а отмена вызывающего распространяется как отмена.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после трёх вариантов отказа.</returns>
    [Fact]
    public async Task DistinguishesBodyTimeoutNetworkFailureAndCallerCancellationAsync()
    {
        await using var services = Services(TimeSpan.FromMilliseconds(200));
        var handler = services.GetRequiredService<StubIdentityHttpHandler>();
        var gateway = services.GetRequiredService<IIdentityGateway>();
        handler.RespondAsync = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new DelayedIdentityContent() });
        Assert.Equal("IDENTITY_UNAVAILABLE", (await gateway.FetchCurrentUserAsync("token")).Error.Code);
        handler.RespondAsync = (_, _) => throw new HttpRequestException("secret-transport-detail");
        var error = (await gateway.FetchCurrentUserAsync("token")).Error;
        Assert.Equal("IDENTITY_UNAVAILABLE", error.Code);
        Assert.DoesNotContain("secret", error.ToString());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.RespondAsync = async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Json("{}");
        };
        using var cancellation = new CancellationTokenSource();
        var pending = gateway.FetchCurrentUserAsync("token", cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    /// <summary>
    /// Проверяет ограничение размера буферизованного ответа до разбора JSON.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после отказа от чрезмерного ответа.</returns>
    [Fact]
    public async Task RejectsOversizedResponseAsync()
    {
        await using var services = Services();
        services.GetRequiredService<StubIdentityHttpHandler>().RespondAsync = (_, _) =>
            Task.FromResult(Json(new string(' ', 64 * 1024 + 1)));
        Assert.Equal("IDENTITY_UNAVAILABLE",
            (await services.GetRequiredService<IIdentityGateway>().FetchCurrentUserAsync("token")).Error.Code);
    }

    /// <summary>
    /// Проверяет ранний отказ при некорректной конфигурации адреса или таймаута.
    /// </summary>
    [Fact]
    public void RejectsInvalidClientConfiguration()
    {
        foreach (var address in new[]
                 {
                     new Uri("relative", UriKind.Relative), new Uri("file:///tmp/identity"),
                     new Uri("https://user:password@example.test"), new Uri("https://example.test/?token=secret"),
                     new Uri("https://example.test/#fragment")
                 })
        {
            Assert.Throws<ArgumentException>(() => new ServiceCollection().AddCatalogIdentityClient(address));
        }

        foreach (var timeout in new[] { TimeSpan.Zero, Timeout.InfiniteTimeSpan, TimeSpan.MaxValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new ServiceCollection().AddCatalogIdentityClient(new Uri("https://identity.example"), timeout));
        }
    }

    /// <summary>
    /// Проверяет, что bearer-токен скрыт даже при включённом Trace-журналировании заголовков HTTP.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки журнала запроса.</returns>
    [Fact]
    public async Task RedactsAuthorizationHeaderInTraceLogsAsync()
    {
        var registrations = new ServiceCollection();
        registrations.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace));
        registrations.AddSingleton<IdentityLogCollector>();
        registrations.AddSingleton<ILoggerProvider>(provider => provider.GetRequiredService<IdentityLogCollector>());
        registrations.AddSingleton<StubIdentityHttpHandler>();
        registrations.AddCatalogIdentityClient(new Uri("https://identity.example"))
            .ConfigurePrimaryHttpMessageHandler(provider => provider.GetRequiredService<StubIdentityHttpHandler>());
        await using var services = registrations.BuildServiceProvider(new ServiceProviderOptions
            { ValidateScopes = true, ValidateOnBuild = true });
        services.GetRequiredService<StubIdentityHttpHandler>().RespondAsync = (_, _) => Task.FromResult(Json(
            "{\"id\":\"11111111-1111-1111-1111-111111111111\",\"role\":\"user\",\"is_active\":true}"));
        Assert.True(
            (await services.GetRequiredService<IIdentityGateway>().FetchCurrentUserAsync("never-log-this-token"))
            .IsSuccess);
        var log = string.Join("\n", services.GetRequiredService<IdentityLogCollector>().Messages);
        Assert.Contains("Authorization", log);
        Assert.DoesNotContain("never-log-this-token", log);
    }

    private ServiceProvider Services(TimeSpan? timeout = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<StubIdentityHttpHandler>();
        services.AddCatalogIdentityClient(new Uri("https://identity.example/prefix/"), timeout)
            .ConfigurePrimaryHttpMessageHandler(provider => provider.GetRequiredService<StubIdentityHttpHandler>());
        return services.BuildServiceProvider(new ServiceProviderOptions
            { ValidateScopes = true, ValidateOnBuild = true });
    }

    private HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
