using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Storefront.Application;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Application.Errors;
using ProductsFlow.Storefront.Host.Api;
using ProductsFlow.Storefront.Infrastructure;
using ProductsFlow.Catalog.Contracts.Grpc;
using ProductsFlow.Contracts.Grpc;
using ProductsFlow.Contracts.Grpc.Common;
using ProductsFlow.Identity.Contracts.Grpc;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Contracts.Grpc;
using ProductsFlow.Security.Identity.Abstractions;
using OrderGetCheckoutQuoteRequest = ProductsFlow.Order.Contracts.Grpc.GetCheckoutQuoteRequest;
using ProtoOrder = ProductsFlow.Order.Contracts.Grpc.Order;
using Xunit;

namespace ProductsFlow.Storefront.Tests;

/// <summary>
/// Интеграционные in-process Kestrel-тесты публичных каналов <c>/api/web/v1</c> и <c>/api/ios/v1</c>:
/// OIDC PKCE вход/выход, CSRF/Origin, Bearer + azp, отказ Redis (Web 503 / iOS 200),
/// обогащение корзины с деградацией и полный цикл checkout/quote/recovery.
/// </summary>
public sealed class BffHostApiContractTests
{
    private static readonly Guid TestUserId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid TestProductId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid TestCartId = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly Guid TestCartVersion = Guid.Parse("44444444-4444-4444-8444-444444444444");
    private static readonly Guid TestLineId = Guid.Parse("55555555-5555-4555-8555-555555555555");
    private static readonly Guid TestOrderId = Guid.Parse("66666666-6666-4666-8666-666666666666");

    /// <summary>Проверяет полный Web OIDC PKCE цикл, защиту open-redirect, CSRF/Origin и отзыв сессии.</summary>
    [Fact]
    public async Task WebAuthFlowEnforcesPkceOpenRedirectAndCsrf()
    {
        await using var host = await BffTestHost.StartAsync();

        // 1. Защита от open redirect
        using (var badLogin = await host.Client.GetAsync("/api/web/v1/auth/login?return_to=https://evil.example"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badLogin.StatusCode);
            Assert.Equal("no-store", badLogin.Headers.CacheControl?.ToString());
            Assert.True(badLogin.Headers.Contains("X-Request-Id"));
        }

        // 2. Валидный login -> 302 в Keycloak с code_challenge_method=S256
        string state;
        using (var login = await host.Client.GetAsync("/api/web/v1/auth/login?return_to=/checkout"))
        {
            Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
            Assert.Equal("no-store", login.Headers.CacheControl?.ToString());
            var location = login.Headers.Location!.AbsoluteUri;
            Assert.Contains("code_challenge_method=S256", location, StringComparison.Ordinal);
            state = ExtractQueryParam(login.Headers.Location!, "state")!;
            Assert.False(string.IsNullOrWhiteSpace(state));
        }

        // 3. Callback с валидным state -> 302 /checkout и __Host-pf_session cookie
        string sessionCookie;
        using (var callback = await host.Client.GetAsync($"/api/web/v1/auth/callback?state={state}&code=auth-code-1"))
        {
            Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
            Assert.Equal("/checkout", callback.Headers.Location!.OriginalString);
            var setCookie = callback.Headers.GetValues("Set-Cookie").Single();
            Assert.StartsWith("__Host-pf_session=", setCookie, StringComparison.Ordinal);
            Assert.Contains("Secure", setCookie, StringComparison.Ordinal);
            Assert.Contains("HttpOnly", setCookie, StringComparison.Ordinal);
            Assert.Contains("SameSite=Lax", setCookie, StringComparison.Ordinal);
            Assert.Contains("Path=/", setCookie, StringComparison.Ordinal);
            sessionCookie = setCookie.Split(';')[0];
        }

        // 4. Повторное использование того же одноразового state -> 400 invalid_oidc_callback
        using (var replayCallback = await host.Client.GetAsync($"/api/web/v1/auth/callback?state={state}&code=auth-code-1"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, replayCallback.StatusCode);
            var json = await replayCallback.Content.ReadAsStringAsync();
            Assert.Contains("invalid_oidc_callback", json, StringComparison.Ordinal);
        }

        // 5. GET /auth/session возвращает authenticated=true и csrf_token
        string csrfToken;
        using (var sessionReq = new HttpRequestMessage(HttpMethod.Get, "/api/web/v1/auth/session"))
        {
            sessionReq.Headers.Add("Cookie", sessionCookie);
            using var sessionResp = await host.Client.SendAsync(sessionReq);
            Assert.Equal(HttpStatusCode.OK, sessionResp.StatusCode);
            using var doc = JsonDocument.Parse(await sessionResp.Content.ReadAsStringAsync());
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("authenticated").GetBoolean());
            csrfToken = doc.RootElement.GetProperty("data").GetProperty("csrf_token").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(csrfToken));
        }

        // 6. POST /auth/logout без X-CSRF-Token -> 403 csrf_failed
        using (var badLogout = new HttpRequestMessage(HttpMethod.Post, "/api/web/v1/auth/logout"))
        {
            badLogout.Headers.Add("Cookie", sessionCookie);
            badLogout.Headers.Add("Origin", "https://shop.example.test");
            using var resp = await host.Client.SendAsync(badLogout);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
            Assert.Contains("csrf_failed", await resp.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // 7. POST /auth/logout с валидным Origin + X-CSRF-Token -> 204 + очистка cookie
        using (var goodLogout = new HttpRequestMessage(HttpMethod.Post, "/api/web/v1/auth/logout"))
        {
            goodLogout.Headers.Add("Cookie", sessionCookie);
            goodLogout.Headers.Add("Origin", "https://shop.example.test");
            goodLogout.Headers.Add("X-CSRF-Token", csrfToken);
            using var resp = await host.Client.SendAsync(goodLogout);
            Assert.Equal(HttpStatusCode.NoContent, resp.StatusCode);
            Assert.Contains("Max-Age=0", resp.Headers.GetValues("Set-Cookie").Single(), StringComparison.Ordinal);
        }
    }

    /// <summary>Проверяет iOS Bearer + azp, деградацию Redis (Web 503 / iOS 200) и WWW-Authenticate: Bearer.</summary>
    [Fact]
    public async Task IosChannelValidatesAzpAndSurvivesRedisOutageWhileWebReturns503()
    {
        await using var host = await BffTestHost.StartAsync();

        // 1. Без токена -> 401 + WWW-Authenticate: Bearer
        using (var anon = await host.Client.GetAsync("/api/ios/v1/me"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
            Assert.Equal("Bearer", anon.Headers.WwwAuthenticate.ToString());
        }

        // 2. Токен с неверным azp (productsflow-web вместо productsflow-ios) -> 401
        var wrongAzpToken = CreateUnsignedJwt(TestUserId, azp: "productsflow-web");
        using (var wrongReq = new HttpRequestMessage(HttpMethod.Get, "/api/ios/v1/me"))
        {
            wrongReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", wrongAzpToken);
            using var resp = await host.Client.SendAsync(wrongReq);
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        // 3. Симулируем полный отказ Redis: Web-сессия даёт 503, но iOS /me и публичный каталог работают (200)!
        host.SessionStore.SimulateOutage = true;

        using (var webReq = new HttpRequestMessage(HttpMethod.Get, "/api/web/v1/me"))
        {
            webReq.Headers.Add("Cookie", "__Host-pf_session=any-session");
            using var webResp = await host.Client.SendAsync(webReq);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, webResp.StatusCode);
            Assert.Contains("upstream_unavailable", await webResp.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        var iosToken = CreateUnsignedJwt(TestUserId, azp: "productsflow-ios");
        using (var iosReq = new HttpRequestMessage(HttpMethod.Get, "/api/ios/v1/me"))
        {
            iosReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", iosToken);
            using var iosResp = await host.Client.SendAsync(iosReq);
            Assert.Equal(HttpStatusCode.OK, iosResp.StatusCode);
            Assert.Equal("no-store", iosResp.Headers.CacheControl?.ToString());
            var json = await iosResp.Content.ReadAsStringAsync();
            Assert.Contains(TestUserId.ToString("D"), json, StringComparison.Ordinal);
        }

        // /health/ready остаётся 200 (degraded), не выводя iOS-поды из ротации.
        using var ready = await host.Client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Contains("degraded", await ready.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>Проверяет обогащение корзины, graceful degradation при сбое Catalog и checkout с канальным Location.</summary>
    [Fact]
    public async Task CartEnrichmentDegradesGracefullyAndCheckoutReturnsChannelLocation()
    {
        await using var host = await BffTestHost.StartAsync();
        var iosToken = CreateUnsignedJwt(TestUserId, azp: "productsflow-ios");

        // 1. GET /cart с рабочим Catalog: product заполнен, product_details_status отсутствует
        using (var cartReq = new HttpRequestMessage(HttpMethod.Get, "/api/ios/v1/cart"))
        {
            cartReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", iosToken);
            using var resp = await host.Client.SendAsync(cartReq);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var line = doc.RootElement.GetProperty("data").GetProperty("lines")[0];
            Assert.Equal("Кофе Арабика", line.GetProperty("product").GetProperty("name").GetString());
            Assert.False(doc.RootElement.GetProperty("meta").TryGetProperty("product_details_status", out _));
        }

        // 2. Сбой Catalog на BatchGetCartProducts -> 200 OK, product=null, meta.product_details_status="unavailable"
        host.CatalogClient.FailBatch = true;
        using (var degradedReq = new HttpRequestMessage(HttpMethod.Get, "/api/ios/v1/cart"))
        {
            degradedReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", iosToken);
            using var resp = await host.Client.SendAsync(degradedReq);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var line = doc.RootElement.GetProperty("data").GetProperty("lines")[0];
            Assert.Equal(JsonValueKind.Null, line.GetProperty("product").ValueKind);
            Assert.Equal("unavailable", doc.RootElement.GetProperty("meta").GetProperty("product_details_status").GetString());
        }

        // 3. GET /orders/checkout-quote -> 200 с amount_minor и RUB
        using (var quoteReq = new HttpRequestMessage(
                   HttpMethod.Get,
                   $"/api/ios/v1/orders/checkout-quote?cart_version={TestCartVersion:D}"))
        {
            quoteReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", iosToken);
            using var resp = await host.Client.SendAsync(quoteReq);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal(300000, doc.RootElement.GetProperty("data").GetProperty("total").GetProperty("amount_minor").GetInt64());
        }

        // 4. POST /orders/checkout -> 201 Created + Location: /api/ios/v1/orders/{order_id}
        var idempotencyKey = Guid.NewGuid().ToString("D");
        var checkoutJson = $$"""
            {
              "cart_version": "{{TestCartVersion:D}}",
              "expected_total": { "amount_minor": 300000, "currency": "RUB" },
              "payment_method_token": "tok_psp_secret"
            }
            """;
        using (var checkoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/ios/v1/orders/checkout"))
        {
            checkoutReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", iosToken);
            checkoutReq.Headers.Add("Idempotency-Key", idempotencyKey);
            checkoutReq.Content = new StringContent(checkoutJson, Encoding.UTF8, "application/json");
            using var resp = await host.Client.SendAsync(checkoutReq);
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            Assert.Equal($"/api/ios/v1/orders/{TestOrderId:D}", resp.Headers.Location?.OriginalString);
            Assert.Equal("no-store", resp.Headers.CacheControl?.ToString());
        }

        // 5. GET /orders/checkout-result -> 200 OK + Location: /api/ios/v1/orders/{order_id}
        using (var resultReq = new HttpRequestMessage(HttpMethod.Get, "/api/ios/v1/orders/checkout-result"))
        {
            resultReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", iosToken);
            resultReq.Headers.Add("Idempotency-Key", idempotencyKey);
            using var resp = await host.Client.SendAsync(resultReq);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Equal($"/api/ios/v1/orders/{TestOrderId:D}", resp.Headers.Location?.OriginalString);
        }

        // 6. 415 при неверном Content-Type и 422 при битом JSON
        using (var badMedia = new HttpRequestMessage(HttpMethod.Post, "/api/ios/v1/cart/lines"))
        {
            badMedia.Headers.Authorization = new AuthenticationHeaderValue("Bearer", iosToken);
            badMedia.Content = new StringContent("plain text", Encoding.UTF8, "text/plain");
            using var resp = await host.Client.SendAsync(badMedia);
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, resp.StatusCode);
        }

        using (var badJson = new HttpRequestMessage(HttpMethod.Post, "/api/ios/v1/cart/lines"))
        {
            badJson.Headers.Authorization = new AuthenticationHeaderValue("Bearer", iosToken);
            badJson.Content = new StringContent("{not-json", Encoding.UTF8, "application/json");
            using var resp = await host.Client.SendAsync(badJson);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, resp.StatusCode);
            Assert.Contains("invalid_body", await resp.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // 7. DELETE /cart/lines/{line_id} -> 204 No Content
        using (var deleteReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/ios/v1/cart/lines/{TestLineId:D}"))
        {
            deleteReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", iosToken);
            using var resp = await host.Client.SendAsync(deleteReq);
            Assert.Equal(HttpStatusCode.NoContent, resp.StatusCode);
        }
    }

    private static string CreateUnsignedJwt(Guid userId, string azp)
    {
        var token = new JwtSecurityToken(
            issuer: "https://sso.example.test/realms/productsflow",
            audience: "productsflow-bff",
            claims:
            [
                new Claim("sub", userId.ToString("D")),
                new Claim("azp", azp)
            ],
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(5));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string? ExtractQueryParam(Uri uri, string key)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx > 0 && string.Equals(pair[..idx], key, StringComparison.Ordinal))
            {
                return Uri.UnescapeDataString(pair[(idx + 1)..]);
            }
        }

        return null;
    }

    private sealed class BffTestHost : IAsyncDisposable
    {
        private readonly WebApplication app;
        public HttpClient Client { get; }
        public FakeCatalogClient CatalogClient { get; }
        public FakeSessionStore SessionStore { get; }

        private BffTestHost(WebApplication app, HttpClient client, FakeCatalogClient catalog, FakeSessionStore sessions)
        {
            this.app = app;
            Client = client;
            CatalogClient = catalog;
            SessionStore = sessions;
        }

        public static async Task<BffTestHost> StartAsync()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["BffApi:AllowedWebOrigins:0"] = "https://shop.example.test",
                    ["BffKeycloak:Authority"] = "https://sso.example.test/realms/productsflow",
                    ["BffKeycloak:AllowLoopbackHttp"] = "true",
                    ["BffRedis:ConnectionString"] = "localhost:6379,abortConnect=false",
                    ["BffRedis:SessionEncryptionKey"] = "test-session-encryption-key"
                })
                .Build();

            builder.Configuration.AddConfiguration(config);
            builder.Services.AddBffApplication();
            builder.Services.Configure<BffApplicationOptions>(builder.Configuration.GetSection(BffApplicationOptions.SectionName));
            builder.Services.Configure<BffApiOptions>(builder.Configuration.GetSection(BffApiOptions.SectionName));
            builder.Services.Configure<BffKeycloakOptions>(builder.Configuration.GetSection(BffKeycloakOptions.SectionName));
            builder.Services.AddBffApiTransport();

            var fakeCatalog = new FakeCatalogClient();
            var fakeOrder = new FakeOrderClient();
            var fakeIdentity = new FakeIdentityClient();
            var fakeSessions = new FakeSessionStore();

            builder.Services.Replace(ServiceDescriptor.Singleton<IBffCatalogClient>(fakeCatalog));
            builder.Services.Replace(ServiceDescriptor.Singleton<IBffOrderClient>(fakeOrder));
            builder.Services.Replace(ServiceDescriptor.Singleton<IBffIdentityClient>(fakeIdentity));
            builder.Services.Replace(ServiceDescriptor.Singleton<IBffTokenExchangeClient>(new FakeTokenExchangeClient()));
            builder.Services.Replace(ServiceDescriptor.Singleton<IBffOidcClient>(new FakeOidcClient()));
            builder.Services.Replace(ServiceDescriptor.Singleton<IBffSessionStore>(fakeSessions));
            builder.Services.Replace(ServiceDescriptor.Singleton<IBffPublicCache>(new PassthroughPublicCache()));
            builder.Services.Replace(ServiceDescriptor.Singleton<IAccessTokenVerifier>(new FakeAccessTokenVerifier()));

            var app = builder.Build();
            app.MapBffApi();
            await app.StartAsync();

            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.First();
            var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
            var client = new HttpClient(handler) { BaseAddress = new Uri(address) };
            return new BffTestHost(app, client, fakeCatalog, fakeSessions);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private sealed class FakeAccessTokenVerifier : IAccessTokenVerifier
    {
        public Task<Result<Guid, DomainError>> VerifyAsync(string token, CancellationToken ct = default)
        {
            var handler = new JwtSecurityTokenHandler();
            if (handler.CanReadToken(token))
            {
                var jwt = handler.ReadJwtToken(token);
                if (Guid.TryParse(jwt.Subject, out var sub))
                {
                    return Task.FromResult(Result.Success<Guid, DomainError>(sub));
                }
            }

            return Task.FromResult(Result.Failure<Guid, DomainError>(
                DomainError.Unauthorized("invalid_token", "Invalid token")));
        }
    }

    private sealed class FakeTokenExchangeClient : IBffTokenExchangeClient
    {
        public Task<BffOutcome<BffTokenExchangeResult>> ExchangeAsync(
            string subjectToken,
            string targetAudience,
            string targetScope,
            CancellationToken cancellationToken) =>
            Task.FromResult(BffOutcome<BffTokenExchangeResult>.Success(
                new BffTokenExchangeResult($"delegated:{targetAudience}:{subjectToken}", DateTimeOffset.UtcNow.AddMinutes(3))));
    }

    private sealed class FakeOidcClient : IBffOidcClient
    {
        public Uri BuildAuthorizationUrl(string state, string nonce, string codeChallenge) =>
            new($"https://sso.example.test/realms/productsflow/protocol/openid-connect/auth?response_type=code&client_id=productsflow-web&state={Uri.EscapeDataString(state)}&nonce={Uri.EscapeDataString(nonce)}&code_challenge={Uri.EscapeDataString(codeChallenge)}&code_challenge_method=S256");

        public Task<BffOutcome<BffOidcTokenResponse>> ExchangeAuthorizationCodeAsync(
            string code,
            string codeVerifier,
            string expectedNonce,
            CancellationToken cancellationToken) =>
            Task.FromResult(BffOutcome<BffOidcTokenResponse>.Success(
                new BffOidcTokenResponse(
                    TestUserId,
                    CreateUnsignedJwt(TestUserId, "productsflow-web"),
                    DateTimeOffset.UtcNow.AddMinutes(3),
                    "refresh-1",
                    "id-token-1")));

        public Task<BffOutcome<BffOidcTokenResponse>> RefreshSessionAsync(string refreshToken, CancellationToken cancellationToken) =>
            ExchangeAuthorizationCodeAsync("refreshed", string.Empty, string.Empty, cancellationToken);

        public Task RevokeSessionAsync(string? refreshToken, string? idToken, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class FakeSessionStore : IBffSessionStore
    {
        private readonly ConcurrentDictionary<string, BffOidcStateRecord> states = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, BffSessionData> sessions = new(StringComparer.Ordinal);
        public bool SimulateOutage { get; set; }

        public Task<BffOutcome<bool>> SaveOidcStateAsync(BffOidcStateRecord stateRecord, TimeSpan ttl, CancellationToken cancellationToken)
        {
            if (SimulateOutage)
            {
                return Task.FromResult(BffOutcome<bool>.Failure(BffErrors.UpstreamUnavailable()));
            }

            states[stateRecord.State] = stateRecord;
            return Task.FromResult(BffOutcome<bool>.Success(true));
        }

        public Task<BffOutcome<BffOidcStateRecord?>> ConsumeOidcStateAsync(string state, CancellationToken cancellationToken)
        {
            if (SimulateOutage)
            {
                return Task.FromResult(BffOutcome<BffOidcStateRecord?>.Failure(BffErrors.UpstreamUnavailable()));
            }

            return Task.FromResult(BffOutcome<BffOidcStateRecord?>.Success(states.TryRemove(state, out var record) ? record : null));
        }

        public Task<BffOutcome<bool>> SaveSessionAsync(BffSessionData session, TimeSpan ttl, CancellationToken cancellationToken)
        {
            if (SimulateOutage)
            {
                return Task.FromResult(BffOutcome<bool>.Failure(BffErrors.UpstreamUnavailable()));
            }

            sessions[session.SessionId] = session;
            return Task.FromResult(BffOutcome<bool>.Success(true));
        }

        public Task<BffOutcome<BffSessionData?>> GetSessionAsync(string sessionId, CancellationToken cancellationToken)
        {
            if (SimulateOutage)
            {
                return Task.FromResult(BffOutcome<BffSessionData?>.Failure(BffErrors.UpstreamUnavailable()));
            }

            return Task.FromResult(BffOutcome<BffSessionData?>.Success(sessions.TryGetValue(sessionId, out var session) ? session : null));
        }

        public Task<BffOutcome<bool>> DeleteSessionAsync(string sessionId, CancellationToken cancellationToken)
        {
            if (SimulateOutage)
            {
                return Task.FromResult(BffOutcome<bool>.Failure(BffErrors.UpstreamUnavailable()));
            }

            return Task.FromResult(BffOutcome<bool>.Success(sessions.TryRemove(sessionId, out _)));
        }

        public Task<bool> IsReadyAsync(CancellationToken cancellationToken) => Task.FromResult(!SimulateOutage);
    }

    private sealed class PassthroughPublicCache : IBffPublicCache
    {
        public async Task<BffOutcome<T>> GetOrCreateAsync<T>(
            string cacheKey,
            Func<CancellationToken, Task<(BffOutcome<T> Outcome, TimeSpan? Ttl)>> factory,
            CancellationToken cancellationToken)
        {
            var (outcome, _) = await factory(cancellationToken);
            return outcome;
        }
    }

    private sealed class FakeCatalogClient : IBffCatalogClient
    {
        public bool FailBatch { get; set; }

        public Task<ListProductCardsResponse> ListProductCardsAsync(ListProductCardsRequest request, string tenantId, CancellationToken cancellationToken)
        {
            var response = new ListProductCardsResponse();
            response.Items.Add(new CatalogItem
            {
                Product = new ProductSummary
                {
                    ProductId = TestProductId.ToString("D"),
                    Name = "Кофе Арабика",
                    Category = "coffee",
                    Price = new Money { AmountMinor = 150000, Currency = "RUB" },
                    ImageUrl = "https://cdn.example/coffee.jpg"
                },
                InStock = true
            });
            return Task.FromResult(response);
        }

        public Task<ProductCard> GetProductCardAsync(GetProductCardRequest request, string tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new ProductCard
            {
                Item = new CatalogItem
                {
                    Product = new ProductSummary
                    {
                        ProductId = TestProductId.ToString("D"),
                        Name = "Кофе Арабика",
                        Category = "coffee",
                        Price = new Money { AmountMinor = 150000, Currency = "RUB" },
                        ImageUrl = "https://cdn.example/coffee.jpg"
                    },
                    InStock = true
                },
                Description = "Свежая обжарка"
            });

        public Task<SearchProductsResponse> SearchProductsAsync(SearchProductsRequest request, string tenantId, CancellationToken cancellationToken)
        {
            var response = new SearchProductsResponse();
            response.Items.Add(new ProductSummary
            {
                ProductId = TestProductId.ToString("D"),
                Name = "Кофе Арабика",
                Category = "coffee",
                Price = new Money { AmountMinor = 150000, Currency = "RUB" },
                ImageUrl = "https://cdn.example/coffee.jpg"
            });
            return Task.FromResult(response);
        }

        public Task<BatchGetCartProductsResponse> BatchGetCartProductsAsync(BatchGetCartProductsRequest request, string tenantId, CancellationToken cancellationToken)
        {
            if (FailBatch)
            {
                throw new RpcException(new Status(StatusCode.Unavailable, "catalog down"));
            }

            var response = new BatchGetCartProductsResponse();
            response.Items.Add(new CartProductSummary
            {
                ProductId = TestProductId.ToString("D"),
                Name = "Кофе Арабика",
                ImageUrl = "https://cdn.example/coffee.jpg"
            });
            return Task.FromResult(response);
        }
    }

    private sealed class FakeIdentityClient : IBffIdentityClient
    {
        public Task<UserProfile> GetCurrentUserProfileAsync(string identityProfileBearerToken, CancellationToken cancellationToken) =>
            Task.FromResult(new UserProfile
            {
                UserId = TestUserId.ToString("D"),
                Role = "user",
                IsActive = true
            });
    }

    private sealed class FakeOrderClient : IBffOrderClient
    {
        private readonly ProtoOrder sampleOrder = CreateSampleOrder();

        public Task<Cart> GetCartAsync(string orderBearerToken, string tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(CreateSampleCart());

        public Task<Cart> AddCartLineAsync(AddCartLineRequest request, string orderBearerToken, string tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(CreateSampleCart());

        public Task<Cart> UpdateCartLineQuantityAsync(UpdateCartLineQuantityRequest request, string orderBearerToken, string tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(CreateSampleCart());

        public Task RemoveCartLineAsync(RemoveCartLineRequest request, string orderBearerToken, string tenantId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<CheckoutQuote> GetCheckoutQuoteAsync(OrderGetCheckoutQuoteRequest request, string orderBearerToken, string tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new CheckoutQuote
            {
                CartVersion = TestCartVersion.ToString("D"),
                Total = new Money { AmountMinor = 300000, Currency = "RUB" }
            });

        public Task<CheckoutResponse> CheckoutAsync(CheckoutRequest request, string orderBearerToken, string tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new CheckoutResponse { Order = sampleOrder, Replayed = false });

        public Task<ProtoOrder> GetCheckoutResultAsync(GetCheckoutResultRequest request, string orderBearerToken, string tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(sampleOrder);

        public Task<ProtoOrder> GetOrderAsync(GetOrderRequest request, string orderBearerToken, string tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(sampleOrder);

        public Task<ProtoOrder> CancelOrderAsync(CancelOrderRequest request, string orderBearerToken, string tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(sampleOrder);

        private static Cart CreateSampleCart()
        {
            var cart = new Cart
            {
                CartId = TestCartId.ToString("D"),
                CartVersion = TestCartVersion.ToString("D"),
                HasLockedLines = false
            };
            cart.Lines.Add(new CartLine
            {
                LineId = TestLineId.ToString("D"),
                ProductId = TestProductId.ToString("D"),
                Quantity = 2,
                Locked = false
            });
            return cart;
        }

        private static ProtoOrder CreateSampleOrder()
        {
            var order = new ProtoOrder
            {
                OrderId = TestOrderId.ToString("D"),
                Status = OrderStatus.Pending,
                CreatedAt = Timestamp.FromDateTimeOffset(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero)),
                Total = new Money { AmountMinor = 300000, Currency = "RUB" }
            };
            order.Lines.Add(new OrderLine
            {
                LineId = TestLineId.ToString("D"),
                ProductId = TestProductId.ToString("D"),
                Quantity = 2,
                UnitPrice = new Money { AmountMinor = 150000, Currency = "RUB" }
            });
            return order;
        }
    }
}
