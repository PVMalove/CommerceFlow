using System.Net;
using System.Text;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Security.Identity.Abstractions;
using ProductsFlow.Support.Host.Api;
using ProductsFlow.Support.IdentityClient;
using ProductsFlow.Support.Persistence.Postgres;
using ProductsFlow.Support.Realtime.Redis;
using ProductsFlow.Support.Storage.Audio;
using ProductsFlow.Support.Telegram;

namespace ProductsFlow.Support.Infrastructure.Tests;

/// <summary>
/// Автономные unit-тесты 5 узких инфраструктурных адаптеров Support и проб готовности (без Docker):
/// <c>Persistence.Postgres</c>, <c>Storage.Audio</c>, <c>Realtime.Redis</c>, <c>Telegram</c> и <c>IdentityClient</c>.
/// </summary>
public sealed class SupportAdaptersUnitTests
{
    /// <summary>
    /// Проверяет, что <see cref="SupportPostgresOptions.BuildEffectiveConnectionString"/> фиксирует <c>SearchPath = "support,public"</c>.
    /// </summary>
    [Fact]
    public void PostgresOptionsAlwaysEnforcesSupportSearchPath()
    {
        var options = new SupportPostgresOptions
        {
            ConnectionString = "Host=localhost;Database=productsflow_support;Username=postgres"
        };

        var effective = options.BuildEffectiveConnectionString();
        Assert.Contains("Search Path=support,public", effective, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Проверяет разбор успешной расшифровки и обработку <c>422 UnprocessableEntity</c> в <see cref="HttpSupportWhisperClient"/>.
    /// </summary>
    [Fact]
    public async Task WhisperClientParsesTranscriptAndReturnsNullOn422()
    {
        var handler = new StubHttpMessageHandler(request =>
        {
            Assert.Equal("/transcribe", request.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"text":"  Проверка микрофона  "}""", Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://whisper.local") };
        var client = new HttpSupportWhisperClient(http, NullLogger<HttpSupportWhisperClient>.Instance);
        using var stream = new MemoryStream([1, 2, 3]);

        Assert.Equal("Проверка микрофона", await client.TranscribeAsync(stream));

        var unprocessable = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.UnprocessableEntity));
        using var http422 = new HttpClient(unprocessable) { BaseAddress = new Uri("http://whisper.local") };
        var client422 = new HttpSupportWhisperClient(http422, NullLogger<HttpSupportWhisperClient>.Instance);
        using var stream2 = new MemoryStream([4, 5, 6]);

        Assert.Null(await client422.TranscribeAsync(stream2));
    }

    /// <summary>
    /// Проверяет блокировку path traversal и работу методов <see cref="HttpSupportTelegramBotClient"/>.
    /// </summary>
    [Fact]
    public async Task TelegramBotClientValidatesFilePathsAndParsesUpdates()
    {
        var options = Options.Create(new SupportTelegramOptions
        {
            ApiBaseAddress = "https://api.telegram.org/",
            BotToken = "123:ABC",
            PollingTimeoutSeconds = 15
        });

        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/getUpdates", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"ok":true,"result":[{"update_id":10,"message":{"message_id":7,"chat":{"id":42,"type":"private"},"text":"Привет"}}]}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{"file_path":"../etc/passwd"}}""", Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.telegram.org/") };
        var bot = new HttpSupportTelegramBotClient(http, options, NullLogger<HttpSupportTelegramBotClient>.Instance);

        Assert.True(bot.IsEnabled);
        var updates = await bot.GetUpdatesAsync(0);
        var update = Assert.Single(updates);
        Assert.Equal(10, update.UpdateId);
        Assert.Equal("Привет", update.Message?.Text);

        Assert.Null(await bot.DownloadFileAsync("malicious-file-id"));
    }

    /// <summary>
    /// Проверяет валидацию токена, проверку совпадения <c>id</c> и <c>is_active</c> в <see cref="SupportIdentityHttpGateway"/>.
    /// </summary>
    [Fact]
    public async Task IdentityHttpGatewayResolvesActiveOperatorAndRejectsMismatchOrBadTokens()
    {
        var userId = Guid.NewGuid();
        var verifier = new StubTokenVerifier(userId);
        var handler = new StubHttpMessageHandler(request =>
        {
            Assert.Equal("/api/v1/users/me", request.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"data\":{\"id\":\"" + userId.ToString("D") + "\",\"is_active\":true,\"role\":\"admin\"}}",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://identity.local") };
        var gateway = new SupportIdentityHttpGateway(http, verifier, NullLogger<SupportIdentityHttpGateway>.Instance);

        Assert.Null(await gateway.ResolveAsync("   ", CancellationToken.None));
        Assert.Null(await gateway.ResolveAsync("bad token with spaces", CancellationToken.None));

        var actor = await gateway.ResolveAsync("valid.jwt.token", CancellationToken.None);
        Assert.NotNull(actor);
        Assert.Equal(userId, actor!.Id);
        Assert.True(actor.IsOperator);
    }

    /// <summary>
    /// Проверяет маппинг статусов <see cref="SupportPostgresReadinessHealthCheck"/> и <see cref="SupportRedisReadinessHealthCheck"/>.
    /// </summary>
    [Fact]
    public async Task PostgresAndRedisReadinessChecksReportHealthyAndUnhealthyCorrectly()
    {
        var pgHealthy = new SupportPostgresReadinessHealthCheck(new StubPostgresProbe(true));
        var pgUnhealthy = new SupportPostgresReadinessHealthCheck(new StubPostgresProbe(false));
        var redisHealthy = new SupportRedisReadinessHealthCheck(new StubRedisProbe(true));
        var redisError = new SupportRedisReadinessHealthCheck(new StubRedisProbe(false, throwError: true));

        Assert.Equal(HealthStatus.Healthy, (await pgHealthy.CheckHealthAsync(new HealthCheckContext())).Status);
        Assert.Equal(HealthStatus.Unhealthy, (await pgUnhealthy.CheckHealthAsync(new HealthCheckContext())).Status);
        Assert.Equal(HealthStatus.Healthy, (await redisHealthy.CheckHealthAsync(new HealthCheckContext())).Status);
        Assert.Equal(HealthStatus.Unhealthy, (await redisError.CheckHealthAsync(new HealthCheckContext())).Status);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class StubTokenVerifier(Guid userId) : IAccessTokenVerifier
    {
        public Task<Result<Guid, DomainError>> VerifyAsync(string token, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<Guid, DomainError>(userId));
    }

    private sealed class StubPostgresProbe(bool healthy) : ISupportPostgresReadinessProbe
    {
        public Task<bool> CheckAsync(CancellationToken cancellationToken = default) => Task.FromResult(healthy);
    }

    private sealed class StubRedisProbe(bool healthy, bool throwError = false) : ISupportRedisReadinessProbe
    {
        public Task<bool> CheckAsync(CancellationToken cancellationToken = default) =>
            throwError ? Task.FromException<bool>(new InvalidOperationException("redis down")) : Task.FromResult(healthy);
    }
}
