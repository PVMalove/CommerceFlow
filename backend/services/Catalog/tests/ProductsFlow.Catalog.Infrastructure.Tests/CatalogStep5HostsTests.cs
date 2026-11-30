using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ProductsFlow.Catalog.Api;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Api.Endpoints;
using ProductsFlow.Catalog.Api.Endpoints.Health;
using ProductsFlow.Catalog.Api.Grpc;
using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Decorators;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Application.Images;
using ProductsFlow.Catalog.Application.Images.Commands;
using ProductsFlow.Catalog.Application.Images.Queries;
using ProductsFlow.Catalog.Application.OwnerProjection;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Queries;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Application.ReadModels.Projections;
using ProductsFlow.Catalog.Application.ReadModels.Queries;
using ProductsFlow.Catalog.Application.Search;
using ProductsFlow.Catalog.Application.Search.Queries;
using ProductsFlow.Catalog.Contracts.Grpc;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Catalog.Host.Migrator;
using ProductsFlow.Catalog.Host.ReadModelWorker;
using ProductsFlow.Catalog.Host.SearchWorker;
using ProductsFlow.Catalog.OutboxWorker;
using ProductsFlow.Catalog.Worker;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Domain.Pagination;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Kernel.Platform.Pagination;
using ProductsFlow.Observability;
using ProductsFlow.Security.Identity.Abstractions;
using ProductsFlow.Security.Identity.Errors;

namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Комплексная верификация Шага 5 (все 6 хостов Catalog):
/// DI <c>ValidateOnBuild = true</c> для всех 6 хостов, модульные Minimal API <see cref="IEndpoint"/>,
/// zero-disk/zero-LOH потоковая загрузка <c>MultipartReader</c>, gRPC <see cref="CatalogQuoteGrpcService"/> + интерцептор,
/// раздельные зонды <c>/health/live</c> и <c>/health/ready</c>, а также Source-Gen процессоры <c>SearchWorker</c> и 6-го хоста <c>ReadModelWorker</c>.
/// </summary>
public sealed class CatalogStep5HostsTests
{
    /// <summary>
    /// Проверяет, что все 6 целевых Polyglot-хостов Catalog (<c>Host.Api</c>, <c>Host.OwnerWorker</c>, <c>Host.OutboxWorker</c>,
    /// <c>Host.SearchWorker</c>, <c>Host.ReadModelWorker</c>, <c>Host.Migrator</c>) собирают DI-граф с <c>ValidateOnBuild = true</c>.
    /// </summary>
    /// <returns>Задача проверки DI-композиции всех 6 хостов.</returns>
    [Fact]
    public async Task AllSixHostsValidateOnBuildWithPolyglotStackAsync()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CatalogSqlServer:ConnectionString"] =
                    "Server=localhost;Database=catalog_write;User Id=sa;Password=Test1234!;Encrypt=False",
                ["CatalogReadModelPostgres:ConnectionString"] =
                    "Host=localhost;Database=catalog_read_model;Username=postgres;Password=postgres",
                ["CatalogSearch:OpenSearchAddress"] = "http://opensearch.local:9200",
                ["CatalogStorage:Endpoint"] = "http://minio-internal:9000",
                ["CatalogStorage:PublicEndpoint"] = "https://cdn.productsflow.local",
                ["CatalogStorage:BucketName"] = "catalog-images",
                ["CatalogStorage:AccessKey"] = "key",
                ["CatalogStorage:SecretKey"] = "secret",
                ["Identity:BaseAddress"] = "http://identity.local:8080",
                ["CatalogSearchWorker:RabbitMqAddress"] = "amqp://rabbitmq.local:5672/",
                ["CatalogSearchWorker:RabbitMqUsername"] = "guest",
                ["CatalogSearchWorker:RabbitMqPassword"] = "guest",
                ["CatalogReadModelWorker:RabbitMqAddress"] = "amqp://rabbitmq.local:5672/",
                ["CatalogReadModelWorker:RabbitMqUsername"] = "guest",
                ["CatalogReadModelWorker:RabbitMqPassword"] = "guest"
            })
            .Build();

        var providerOptions = new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true };

        // 1. Host.Api (полный Polyglot Stack + Scrutor REPR IEndpoint [17 файлов] + FluentValidation + gRPC + Health Checks)
        await using (var apiProvider = new ServiceCollection()
                         .AddSingleton<IConfiguration>(config)
                         .AddLogging()
                         .AddCatalogApi(config, enableRedisCache: false)
                         .BuildServiceProvider(providerOptions))
        {
            var endpoints = apiProvider.GetServices<IEndpoint>().ToArray();
            Assert.Equal(17, endpoints.Length);
            Assert.NotNull(apiProvider.GetRequiredService<CatalogGrpcExceptionInterceptor>());
        }

        // 2. Host.OwnerWorker (MS SQL Server)
        await using (var ownerProvider = new ServiceCollection()
                         .AddSingleton<IConfiguration>(config)
                         .AddLogging()
                         .AddCatalogSqlServerOwnerWorker(o =>
                         {
                             o.Address = new Uri("amqp://rabbitmq.local:5672/");
                             o.Username = "guest";
                             o.Password = "guest";
                         })
                         .BuildServiceProvider(providerOptions))
        {
            Assert.NotNull(ownerProvider.GetRequiredService<CatalogOwnerProjectionWorker>());
        }

        // 3. Host.OutboxWorker (MS SQL Server)
        await using (var outboxProvider = new ServiceCollection()
                         .AddSingleton<IConfiguration>(config)
                         .AddLogging()
                         .AddCatalogSqlServerOutboxWorker(o =>
                         {
                             o.Address = new Uri("amqp://rabbitmq.local:5672/");
                             o.Username = "guest";
                             o.Password = "guest";
                         })
                         .BuildServiceProvider(providerOptions))
        {
            Assert.NotNull(outboxProvider.GetRequiredService<CatalogOutboxWorker>());
        }

        // 4. Host.SearchWorker (OpenSearch + SQL Server OwnerSearchStateStore)
        await using (var searchProvider = new ServiceCollection()
                         .AddSingleton<IConfiguration>(config)
                         .AddLogging()
                         .AddCatalogSearchWorker()
                         .BuildServiceProvider(providerOptions))
        {
            Assert.NotNull(searchProvider.GetRequiredService<CatalogSearchWorker>());
            Assert.NotNull(searchProvider.GetRequiredService<CatalogSearchEventProcessor>());
        }

        // 5. Host.ReadModelWorker (6-й хост: строго изолированный PostgreSQL Read-Model без SQL Server / OpenSearch / MinIO / IdentityClient!)
        await using (var readModelProvider = new ServiceCollection()
                         .AddSingleton<IConfiguration>(config)
                         .AddLogging()
                         .AddCatalogReadModelWorker()
                         .BuildServiceProvider(providerOptions))
        {
            Assert.NotNull(readModelProvider.GetRequiredService<CatalogReadModelWorker>());
            Assert.NotNull(readModelProvider.GetRequiredService<CatalogReadModelEventProcessor>());
            Assert.Null(readModelProvider.GetService<IIdentityGateway>());
            Assert.Null(readModelProvider.GetService<IProductSearchReader>());
            Assert.Null(readModelProvider.GetService<IProductImageStorage>());
        }

        // 6. Host.Migrator (Polyglot migrations + storage bootstrap + search reindex)
        await using (var migratorProvider = new ServiceCollection()
                         .AddSingleton<IConfiguration>(config)
                         .AddLogging()
                         .AddCatalogPolyglotMigrator()
                         .AddCatalogStorageBootstrapper()
                         .AddCatalogSearchReindexMigrator()
                         .BuildServiceProvider(providerOptions))
        {
            Assert.NotNull(migratorProvider.GetRequiredService<IProductSearchReindexer>());
        }
    }

    /// <summary>
    /// Проверяет реальные HTTP-маршруты новых срезов <c>Host.Api</c> на локальном Kestrel:
    /// <c>/health/live</c>, <c>/health/ready</c>, <c>/api/v1/products/search</c>, <c>/api/v1/catalog/cards</c>
    /// и zero-disk потоковую загрузку <c>PUT /api/v1/products/{id}/image</c> через <c>MultipartReader</c> + <c>PooledChunkedReadStream</c>.
    /// </summary>
    /// <returns>Задача проверки HTTP-маршрутов.</returns>
    [Fact]
    public async Task HostApiEndpointsServeSearchCardsHealthAndZeroDiskMultipartUploadAsync()
    {
        var userId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var isReady = true;
        byte[]? uploadedBytes = null;
        string? uploadedContentType = null;
        long uploadedLength = 0;
        var nextReplaced = false;

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        builder.Services.AddCatalogApiTransport();
        builder.Services.AddProductsFlowWebObservability(
            builder.Configuration,
            serviceName: "catalog-api-test",
            meterNames: [CatalogApplicationMetrics.MeterName]);
        builder.Services.AddSingleton<IAccessTokenVerifier>(new StubTokenVerifier(userId));
        builder.Services.AddHealthChecks().AddCheck(
            "stub-ready",
            () => isReady ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("db down"),
            tags: [GetReadinessEndpoint.ReadyTag]);

        var searchCalls = 0;
        var cardsCalls = 0;
        Guid? cardViewerId = null;
        Guid? uploadActorId = null;

        // Заглушки CQRS-хэндлеров, обёрнутые реальным ValidationQueryHandlerDecorator из Catalog.Application.
        builder.Services.AddTransient<IQueryHandler<SearchProductsQuery, Page<ProductView>>>(_ =>
            new ValidationQueryHandlerDecorator<SearchProductsQuery, Page<ProductView>>(
                new DelegateQueryHandler<SearchProductsQuery, Page<ProductView>>((query, _) =>
                {
                    Interlocked.Increment(ref searchCalls);
                    var item = new ProductView(productId, "Телефон", "Описание", 499.90m, "phones", userId, true,
                        "https://cdn/img.jpg");
                    return Task.FromResult(Result.Success<Page<ProductView>, DomainError>(
                        new Page<ProductView>([item], new PageInfo("cursor-2", null, true, false))));
                }),
                [new SearchProductsQueryValidator()]));

        builder.Services.AddTransient<IQueryHandler<ListProductCardsQuery, Page<CatalogProductCardView>>>(_ =>
            new ValidationQueryHandlerDecorator<ListProductCardsQuery, Page<CatalogProductCardView>>(
                new DelegateQueryHandler<ListProductCardsQuery, Page<CatalogProductCardView>>((query, _) =>
                {
                    Interlocked.Increment(ref cardsCalls);
                    Assert.True(query.OnlyInStock);
                    Assert.Equal(CatalogProductCardSortOption.Popular, query.Sort);
                    var card = new CatalogProductCardView(
                        productId, "Телефон", "Описание", 499.90m, "phones", userId, "user",
                        true, 12, true, 99, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "https://cdn/img.jpg");
                    return Task.FromResult(Result.Success<Page<CatalogProductCardView>, DomainError>(
                        new Page<CatalogProductCardView>([card], new PageInfo("cards-2", null, true, false))));
                }),
                [new ListProductCardsQueryValidator()]));

        builder.Services.AddTransient<IQueryHandler<GetProductCardQuery, CatalogProductCardView>>(_ =>
            new DelegateQueryHandler<GetProductCardQuery, CatalogProductCardView>((query, _) =>
            {
                cardViewerId = query.Actor?.Id;
                var card = new CatalogProductCardView(
                    query.ProductId, "Телефон", "Описание", 499.90m, "phones", userId, "user",
                    true, 5, true, 15, true, null, DateTimeOffset.UtcNow, null);
                return Task.FromResult(Result.Success<CatalogProductCardView, DomainError>(card));
            }));

        builder.Services.AddTransient<ICommandHandler<UpsertProductImageCommand, ProductImageMutationView>>(_ =>
            new DelegateCommandHandler<UpsertProductImageCommand, ProductImageMutationView>(async (cmd, ct) =>
            {
                uploadActorId = cmd.Actor.Id;
                using var memory = new MemoryStream();
                await cmd.Content.CopyToAsync(memory, ct);
                uploadedBytes = memory.ToArray();
                uploadedContentType = cmd.ContentType;
                uploadedLength = cmd.ContentLengthBytes;
                return Result.Success<ProductImageMutationView, DomainError>(
                    new ProductImageMutationView(nextReplaced));
            }));

        await using var app = builder.Build();
        app.MapCatalogApi();
        await app.StartAsync();

        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

            // 1. /health/live, /health/ready и /metrics (Prometheus scrape)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
            using (var metricsResponse = await client.GetAsync("/metrics"))
            {
                Assert.Equal(HttpStatusCode.OK, metricsResponse.StatusCode);
                var metricsText = await metricsResponse.Content.ReadAsStringAsync();
                Assert.Contains("# TYPE ", metricsText);
            }

            isReady = false;
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);

            // 2. Поиск OpenSearch (/api/v1/products/search) + ValidationQueryHandlerDecorator в Application (400 до вызова хэндлера!)
            using var invalidSearch = await client.GetAsync("/api/v1/products/search?limit=0&sort=bogus&min_price=NaN");
            Assert.Equal(HttpStatusCode.BadRequest, invalidSearch.StatusCode);
            using var invalidSearchDoc = JsonDocument.Parse(await invalidSearch.Content.ReadAsStringAsync());
            Assert.Equal("general_multiple_validation_errors",
                invalidSearchDoc.RootElement.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(3, invalidSearchDoc.RootElement.GetProperty("error").GetProperty("details").GetArrayLength());
            Assert.Equal(0, searchCalls);

            using var searchResponse = await client.GetAsync("/api/v1/products/search?q=phone&sort=relevance&limit=10");
            Assert.Equal(HttpStatusCode.OK, searchResponse.StatusCode);
            Assert.True(searchResponse.Headers.Contains("X-Request-ID"));
            using var searchDoc = JsonDocument.Parse(await searchResponse.Content.ReadAsStringAsync());
            Assert.Equal("cursor-2", searchDoc.RootElement.GetProperty("meta").GetProperty("next_cursor").GetString());
            Assert.Equal(productId, searchDoc.RootElement.GetProperty("data")[0].GetProperty("id").GetGuid());
            Assert.Equal(1, searchCalls);

            // 3. Кросс-сервисная Read-Model витрина (/api/v1/catalog/cards и /{id}): привязка bool? (422) и Application-валидация (400)
            using var malformedBoolCards = await client.GetAsync("/api/v1/catalog/cards?only_in_stock=maybe&sort=invalid");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, malformedBoolCards.StatusCode);
            Assert.Equal(0, cardsCalls);

            using var invalidCards = await client.GetAsync("/api/v1/catalog/cards?limit=0&sort=invalid");
            Assert.Equal(HttpStatusCode.BadRequest, invalidCards.StatusCode);
            Assert.Equal(0, cardsCalls);

            using var cardsResponse =
                await client.GetAsync("/api/v1/catalog/cards?only_in_stock=true&sort=popular&limit=10");
            Assert.Equal(HttpStatusCode.OK, cardsResponse.StatusCode);
            using var cardsDoc = JsonDocument.Parse(await cardsResponse.Content.ReadAsStringAsync());
            Assert.Equal(99, cardsDoc.RootElement.GetProperty("data")[0].GetProperty("total_sold_count").GetInt64());
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/catalog/cards/{productId}")).StatusCode);
            Assert.Null(cardViewerId);
            Assert.Equal(1, cardsCalls);

            // Проверка O(1) OptionalActor.BindAsync через HttpContext.Features (с валидным и невалидным токеном!)
            using (var authCardReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/catalog/cards/{productId}"))
            {
                authCardReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "valid-jwt");
                using var authCardResp = await client.SendAsync(authCardReq);
                Assert.Equal(HttpStatusCode.OK, authCardResp.StatusCode);
                Assert.Equal(userId, cardViewerId);
            }

            using (var badCardReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/catalog/cards/{productId}"))
            {
                badCardReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "bad-jwt");
                using var badCardResp = await client.SendAsync(badCardReq);
                Assert.Equal(HttpStatusCode.Unauthorized, badCardResp.StatusCode);
            }

            // 4. Zero-disk потоковая загрузка multipart/form-data + AuthenticatedActor.BindAsync (201 Created, затем 200 OK при замене)
            byte[] jpegPayload = [0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0xAA, 0xBB];
            using (var form = new MultipartFormDataContent())
            {
                var fileContent = new ByteArrayContent(jpegPayload);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                form.Add(fileContent, "file", "photo.jpg");

                using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/products/{productId}/image")
                    { Content = form };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "valid-jwt");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            }

            Assert.Equal(userId, uploadActorId);
            Assert.Equal(jpegPayload, uploadedBytes);
            Assert.Equal("image/jpeg", uploadedContentType);
            Assert.Equal(jpegPayload.Length, uploadedLength);

            nextReplaced = true;
            using (var form = new MultipartFormDataContent())
            {
                var fileContent = new ByteArrayContent(jpegPayload);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                form.Add(fileContent, "file", "photo2.jpg");

                using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/products/{productId}/image")
                    { Content = form };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "valid-jwt");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>
    /// Проверяет gRPC-сервис <see cref="CatalogQuoteGrpcService"/> и <see cref="CatalogGrpcExceptionInterceptor"/>:
    /// выдачу котировки, маппинг доменных ошибок в точные <see cref="StatusCode"/> и экранирование необработанных исключений.
    /// </summary>
    /// <returns>Задача проверки gRPC-слоя.</returns>
    [Fact]
    public async Task GrpcQuoteServiceAndExceptionInterceptorMapDomainErrorsAndMaskInternalsAsync()
    {
        var actorId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        Result<CheckoutQuoteView, DomainError> nextResult = Result.Success<CheckoutQuoteView, DomainError>(
            new CheckoutQuoteView(productId, "Flagship", 19950, 2, 0));

        var singleCalls = 0;
        var batchCalls = 0;
        var handler =
            new DelegateQueryHandler<GetCheckoutQuoteQuery, CheckoutQuoteView>((_, _) =>
            {
                singleCalls++;
                return Task.FromResult(nextResult);
            });
        var batchHandler =
            new DelegateQueryHandler<GetCheckoutQuotesBatchQuery, IReadOnlyList<CheckoutQuoteView>>((query, _) =>
            {
                batchCalls++;
                IReadOnlyList<CheckoutQuoteView> views = query.Items
                    .Select(item => new CheckoutQuoteView(item.ProductId, "BatchItem", 19950, item.Quantity, 0))
                    .ToArray();
                return Task.FromResult(Result.Success<IReadOnlyList<CheckoutQuoteView>, DomainError>(views));
            });
        var service = new CatalogQuoteGrpcService(handler, batchHandler, new CatalogActorAccessor());
        var callContext = CreateGrpcContext(actorId);

        // 0. Пакетная котировка выполняется одним батчевым вызовом без N+1 обращений к одиночному обработчику
        var secondProductId = Guid.NewGuid();
        var batchReply = await service.GetCheckoutQuotesBatch(
            new GetCheckoutQuotesBatchRequest
            {
                Items =
                {
                    new GetCheckoutQuoteRequest { ProductId = productId.ToString("D"), Quantity = 2 },
                    new GetCheckoutQuoteRequest { ProductId = secondProductId.ToString("D"), Quantity = 3 }
                }
            },
            callContext);
        Assert.Equal(2, batchReply.Quotes.Count);
        Assert.Equal(1, batchCalls);
        Assert.Equal(0, singleCalls);

        // 1. Успешная котировка
        var reply = await service.GetCheckoutQuote(
            new GetCheckoutQuoteRequest { ProductId = productId.ToString("D"), Quantity = 2 },
            callContext);
        Assert.Equal(19950, reply.UnitPriceKopecks);
        Assert.Equal(2, reply.Quantity);
        Assert.Equal("Flagship", reply.Description);

        // 2. Невалидный GUID -> InvalidArgument
        var invalidId = await Assert.ThrowsAsync<RpcException>(() =>
            service.GetCheckoutQuote(new GetCheckoutQuoteRequest { ProductId = "not-a-guid", Quantity = 1 },
                callContext));
        Assert.Equal(StatusCode.InvalidArgument, invalidId.StatusCode);

        // 3. Маппинг DomainError -> gRPC StatusCode
        nextResult = Result.Failure<CheckoutQuoteView, DomainError>(CatalogApplicationErrors.ProductNotFound());
        Assert.Equal(StatusCode.NotFound, (await Assert.ThrowsAsync<RpcException>(() =>
            service.GetCheckoutQuote(new GetCheckoutQuoteRequest { ProductId = productId.ToString("D"), Quantity = 1 },
                callContext))).StatusCode);

        nextResult = Result.Failure<CheckoutQuoteView, DomainError>(
            DomainError.Conflict("CHECKOUT_QUOTE_PRODUCT_HIDDEN", "Товар недоступен для оформления"));
        Assert.Equal(StatusCode.FailedPrecondition, (await Assert.ThrowsAsync<RpcException>(() =>
            service.GetCheckoutQuote(new GetCheckoutQuoteRequest { ProductId = productId.ToString("D"), Quantity = 1 },
                callContext))).StatusCode);

        nextResult = Result.Failure<CheckoutQuoteView, DomainError>(CatalogApplicationErrors.IdentityUnavailable());
        Assert.Equal(StatusCode.Unavailable, (await Assert.ThrowsAsync<RpcException>(() =>
            service.GetCheckoutQuote(new GetCheckoutQuoteRequest { ProductId = productId.ToString("D"), Quantity = 1 },
                callContext))).StatusCode);

        // 4. Интерцептор экранирует неожиданные сбои без утечки секретов и маппит отмену клиента в Cancelled
        var interceptor = new CatalogGrpcExceptionInterceptor(NullLogger<CatalogGrpcExceptionInterceptor>.Instance);
        var masked = await Assert.ThrowsAsync<RpcException>(() => interceptor.UnaryServerHandler<string, string>(
            "req",
            callContext,
            (_, _) => throw new InvalidOperationException("secret-sql-password")));
        Assert.Equal(StatusCode.Internal, masked.StatusCode);
        Assert.DoesNotContain("secret", masked.Status.Detail);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelledContext = CreateGrpcContext(actorId, cts.Token);
        var cancelled = await Assert.ThrowsAsync<RpcException>(() => interceptor.UnaryServerHandler<string, string>(
            "req",
            cancelledContext,
            (_, ctx) => throw new OperationCanceledException(ctx.CancellationToken)));
        Assert.Equal(StatusCode.Cancelled, cancelled.StatusCode);
    }

    /// <summary>
    /// Проверяет <see cref="CatalogSearchEventProcessor"/>: Source-Gen парсинг <c>product.*.v2</c> / <c>user.*.v1</c>,
    /// политику deny-by-default для неизвестного владельца, обновление владельца и tombstone удаления.
    /// </summary>
    /// <returns>Задача проверки процессора SearchWorker.</returns>
    [Fact]
    public async Task SearchWorkerEventProcessorIndexesProductsWithDenyByDefaultAndUpdatesOwnersAsync()
    {
        var indexer = new RecordingSearchIndexer();
        var ownerStore = new InMemoryOwnerSearchStateStore();
        var processor = new CatalogSearchEventProcessor(
            new CatalogSearchEventParser(new IdentityEventParser()),
            indexer,
            ownerStore);

        var productId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();

        var emptyTrace = new Dictionary<string, string>();

        // 1. До события Identity владелец неизвестен -> deny-by-default (ownerIsActive = false)
        var createdJson = Encoding.UTF8.GetBytes(
            $$"""{"product_id":"{{productId:D}}","user_id":"{{ownerId:D}}","name":"Phone","description":"Desc","category":"phones","price":500,"is_active":true,"search_revision":1}""");
        await processor.ProcessAsync(new IncomingEvent(createdJson, "1", "product.created.v2", "product.created.v2",
            emptyTrace));
        Assert.Single(indexer.Indexed);
        Assert.False(indexer.Indexed[0].OwnerIsActive);

        // 2. Событие активации владельца -> сохраняется в store и пробрасывается SetOwnerActiveAsync(true)
        var activatedUserJson = Encoding.UTF8.GetBytes($$"""{"user_id":"{{ownerId:D}}","is_active":true}""");
        await processor.ProcessAsync(new IncomingEvent(activatedUserJson, "10", "user.activated.v1",
            "user.activated.v1", emptyTrace));
        Assert.Single(indexer.OwnerUpdates);
        Assert.True(indexer.OwnerUpdates[0].IsActive);

        // 3. Повторное обновление товара теперь индексируется с ownerIsActive = true
        var updatedJson = Encoding.UTF8.GetBytes(
            $$"""{"product_id":"{{productId:D}}","user_id":"{{ownerId:D}}","name":"Phone Pro","description":"Desc","category":"phones","price":600,"is_active":true,"search_revision":2}""");
        await processor.ProcessAsync(new IncomingEvent(updatedJson, "2", "product.updated.v2", "product.updated.v2",
            emptyTrace));
        Assert.True(indexer.Indexed[1].OwnerIsActive);

        // 4. Tombstone удаления товара
        var deletedJson = Encoding.UTF8.GetBytes(
            $$"""{"product_id":"{{productId:D}}","user_id":"{{ownerId:D}}","search_revision":3}""");
        await processor.ProcessAsync(new IncomingEvent(deletedJson, "3", "product.deleted.v2", "product.deleted.v2",
            emptyTrace));
        Assert.Single(indexer.Deleted);
        Assert.Equal(3, indexer.Deleted[0].SearchRevision);
    }

    /// <summary>Повтор доставки снова обновляет индекс после частичного отказа проекции владельца.</summary>
    [Fact]
    public async Task SearchWorkerRetriesOwnerUpdateAfterIndexFailureAsync()
    {
        var indexer = new RecordingSearchIndexer { OwnerUpdateFailure = new HttpRequestException() };
        var processor = new CatalogSearchEventProcessor(
            new CatalogSearchEventParser(new IdentityEventParser()), indexer, new InMemoryOwnerSearchStateStore());
        var ownerId = Guid.NewGuid();
        var payload = Encoding.UTF8.GetBytes($$"""{"user_id":"{{ownerId:D}}","is_active":false}""");
        var message = new IncomingEvent(payload, "10", "user.deactivated.v1", "user.deactivated.v1",
            new Dictionary<string, string>());

        await Assert.ThrowsAsync<HttpRequestException>(() => processor.ProcessAsync(message));
        await processor.ProcessAsync(message);

        Assert.Equal((ownerId, false), Assert.Single(indexer.OwnerUpdates));
    }

    /// <summary>
    /// Проверяет 6-й хост (<see cref="CatalogReadModelEventProcessor"/>):
    /// Source-Gen разбор и маршрутизацию событий всех 4 микросервисов (<c>Catalog</c>, <c>Identity</c>, <c>Inventory</c>, <c>Order</c>).
    /// </summary>
    /// <returns>Задача проверки процессора ReadModelWorker.</returns>
    [Fact]
    public async Task ReadModelWorkerEventProcessorProjectsAllFourMicroservicesAsync()
    {
        var catalogCommands = new List<ProjectProductCatalogSnapshotCommand>();
        var inventoryCommands = new List<ProjectInventoryStockCommand>();
        var orderCommands = new List<ProjectOrderSalesCommand>();
        var projector = new RecordingCardProjector();

        var processor = new CatalogReadModelEventProcessor(
            new CatalogReadModelEventParser(new IdentityEventParser()),
            new DelegateUnitCommandHandler<ProjectProductCatalogSnapshotCommand>((cmd, _) =>
            {
                catalogCommands.Add(cmd);
                return Task.FromResult(UnitResult.Success<DomainError>());
            }),
            new DelegateUnitCommandHandler<ProjectInventoryStockCommand>((cmd, _) =>
            {
                inventoryCommands.Add(cmd);
                return Task.FromResult(UnitResult.Success<DomainError>());
            }),
            new DelegateUnitCommandHandler<ProjectOrderSalesCommand>((cmd, _) =>
            {
                orderCommands.Add(cmd);
                return Task.FromResult(UnitResult.Success<DomainError>());
            }),
            projector);

        var product1 = Guid.NewGuid();
        var product2 = Guid.NewGuid();
        var ownerId = Guid.NewGuid();

        var emptyTrace = new Dictionary<string, string>();

        // 1. Catalog: created + image_updated + deleted
        var productJson = Encoding.UTF8.GetBytes(
            $$"""{"product_id":"{{product1:D}}","user_id":"{{ownerId:D}}","name":"Laptop","description":"Pro","category":"tech","price":1500.50,"is_active":true,"search_revision":1}""");
        await processor.ProcessAsync(new IncomingEvent(productJson, "1", "product.created.v2", "product.created.v2",
            emptyTrace));
        Assert.Single(catalogCommands);
        Assert.NotNull(catalogCommands[0].Snapshot);

        var imageJson =
            Encoding.UTF8.GetBytes($$"""{"product_id":"{{product1:D}}","s3_key":"products/{{product1:D}}/image"}""");
        await processor.ProcessAsync(new IncomingEvent(imageJson, "2", "product.image_updated.v2",
            "product.image_updated.v2", emptyTrace));
        Assert.Single(projector.Images);

        // 2. Identity: user.role_changed.v1
        var identityJson = Encoding.UTF8.GetBytes($$"""{"user_id":"{{ownerId:D}}","new_role":"admin"}""");
        await processor.ProcessAsync(new IncomingEvent(identityJson, "50", "user.role_changed.v1",
            "user.role_changed.v1", emptyTrace));
        Assert.Single(projector.Owners);
        Assert.Equal("admin", projector.Owners[0].Role);
        Assert.Equal(50L, projector.Owners[0].OutboxVersion);

        // 3. Inventory: inventory.stock_updated.v1
        var inventoryJson =
            Encoding.UTF8.GetBytes(
                $$"""{"product_id":"{{product1:D}}","available_stock":25,"reserved_stock":3,"version":77}""");
        await processor.ProcessAsync(new IncomingEvent(inventoryJson, "77", "inventory.stock_updated.v1",
            "inventory.stock_updated.v1", emptyTrace));
        Assert.Single(inventoryCommands);
        Assert.Equal(25, inventoryCommands[0].AvailableStock);
        Assert.Equal(77L, inventoryCommands[0].InventoryVersion);

        // 4. Order: order.completed.v1 с массивом items[]
        var orderJson = Encoding.UTF8.GetBytes(
            $$"""{"version":1,"items":[{"product_id":"{{product1:D}}","quantity":2},{"product_id":"{{product2:D}}","quantity":5},{"product_id":"{{product1:D}}","quantity":3}]}""");
        await processor.ProcessAsync(new IncomingEvent(orderJson, "101", "order.completed.v1", "order.completed.v1",
            emptyTrace));
        Assert.Equal(2, orderCommands.Count);
        Assert.Equal(5, orderCommands[0].SoldDelta);
        Assert.Equal(5, orderCommands[1].SoldDelta);
        Assert.All(orderCommands, command => Assert.Equal(101, command.OrderEventVersion));
    }

    private static TestServerCallContext CreateGrpcContext(Guid subjectId,
        CancellationToken cancellationToken = default)
    {
        var httpContext = new DefaultHttpContext();
        var identity = new ClaimsIdentity([new Claim("sub", subjectId.ToString("D"))], "Bearer");
        httpContext.User = new ClaimsPrincipal(identity);
        httpContext.Request.Headers.Authorization = "Bearer valid-grpc-token";
        return new TestServerCallContext(httpContext, cancellationToken);
    }

    private sealed class StubTokenVerifier(Guid subject) : IAccessTokenVerifier
    {
        public Task<Result<Guid, DomainError>> VerifyAsync(string token, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(
                token == "valid-jwt"
                    ? Result.Success<Guid, DomainError>(subject)
                    : Result.Failure<Guid, DomainError>(AuthenticationErrors.InvalidToken()));
        }
    }

    private sealed class DelegateQueryHandler<TQuery, TResponse>(
        Func<TQuery, CancellationToken, Task<Result<TResponse, DomainError>>> execute)
        : IQueryHandler<TQuery, TResponse>
        where TQuery : IQuery<TResponse>
    {
        public Task<Result<TResponse, DomainError>> Handle(TQuery query, CancellationToken cancellationToken) =>
            execute(query, cancellationToken);
    }

    private sealed class DelegateCommandHandler<TCommand, TResponse>(
        Func<TCommand, CancellationToken, Task<Result<TResponse, DomainError>>> execute)
        : ICommandHandler<TCommand, TResponse>
        where TCommand : ICommand<TResponse>
    {
        public Task<Result<TResponse, DomainError>> Handle(TCommand command, CancellationToken cancellationToken) =>
            execute(command, cancellationToken);
    }

    private sealed class DelegateUnitCommandHandler<TCommand>(
        Func<TCommand, CancellationToken, Task<UnitResult<DomainError>>> execute) : ICommandHandler<TCommand>
        where TCommand : ICommand
    {
        public Task<UnitResult<DomainError>> Handle(TCommand command, CancellationToken cancellationToken) =>
            execute(command, cancellationToken);
    }

    private sealed class RecordingSearchIndexer : IProductSearchIndexer
    {
        internal List<(ProductSearchSnapshot Snapshot, bool OwnerIsActive)> Indexed
        {
            get;
        } = [];

        internal List<ProductSearchTombstone> Deleted
        {
            get;
        } = [];

        internal List<(Guid UserId, bool IsActive)> OwnerUpdates
        {
            get;
        } = [];

        internal Exception? OwnerUpdateFailure
        {
            get;
            set;
        }

        public Task IndexAsync(ProductSearchSnapshot snapshot, bool ownerIsActive,
            CancellationToken cancellationToken = default)
        {
            Indexed.Add((snapshot, ownerIsActive));
            return Task.CompletedTask;
        }

        public Task DeleteAsync(ProductSearchTombstone tombstone, CancellationToken cancellationToken = default)
        {
            Deleted.Add(tombstone);
            return Task.CompletedTask;
        }

        public Task SetOwnerActiveAsync(Guid userId, bool isActive, CancellationToken cancellationToken = default)
        {
            if (OwnerUpdateFailure is { } failure)
            {
                OwnerUpdateFailure = null;
                return Task.FromException(failure);
            }

            OwnerUpdates.Add((userId, isActive));
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryOwnerSearchStateStore : IOwnerSearchStateStore
    {
        private readonly Dictionary<Guid, OwnerSearchState> map = [];

        public Task<OwnerSearchState?> GetAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(this.map.TryGetValue(userId, out var state) ? state : null);
        }

        public Task<bool> UpsertAsync(OwnerSearchState state, CancellationToken cancellationToken = default)
        {
            if (this.map.TryGetValue(state.UserId, out var existing)
                && existing.LastAppliedOutboxId >= state.LastAppliedOutboxId)
            {
                return Task.FromResult(false);
            }

            this.map[state.UserId] = state;
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingCardProjector : ICatalogProductCardProjector
    {
        internal List<(ProductId ProductId, string? Key)> Images
        {
            get;
        } = [];

        internal List<(OwnerId OwnerId, string? Role, bool? IsActive, long OutboxVersion)> Owners
        {
            get;
        } = [];

        public Task<bool> UpsertCatalogSnapshotAsync(ProductState snapshot,
            CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> MarkDeletedAsync(ProductId productId, SearchRevision searchRevision,
            CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task ApplyImageMetadataAsync(ProductId productId, string? imageS3Key, DateTimeOffset? imageUpdatedAtUtc,
            CancellationToken cancellationToken = default)
        {
            Images.Add((productId, imageS3Key));
            return Task.CompletedTask;
        }

        public Task<int> ApplyOwnerStateAsync(OwnerId ownerId, string? role, bool? isActive, long outboxVersion,
            CancellationToken cancellationToken = default)
        {
            Owners.Add((ownerId, role, isActive, outboxVersion));
            return Task.FromResult(1);
        }

        public Task<bool> ApplyInventoryStockAsync(ProductId productId, int availableStock, int reservedStock,
            long inventoryVersion, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> ApplyOrderCompletedAsync(ProductId productId, int soldDelta, DateTimeOffset soldAtUtc,
            long orderEventVersion, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class TestServerCallContext : ServerCallContext
    {
        private readonly CancellationToken cancellationToken;
        private readonly Dictionary<object, object> userState = [];

        public TestServerCallContext(HttpContext httpContext, CancellationToken cancellationToken)
        {
            this.cancellationToken = cancellationToken;
            this.userState["__HttpContext"] = httpContext;
        }

        protected override string MethodCore => "/productsflow.catalog.v1.CatalogQuoteService/GetCheckoutQuote";
        protected override string HostCore => "localhost:8081";
        protected override string PeerCore => "ipv4:127.0.0.1:50000";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(1);

        protected override Metadata RequestHeadersCore
        {
            get;
        } = [];

        protected override CancellationToken CancellationTokenCore => this.cancellationToken;

        protected override Metadata ResponseTrailersCore
        {
            get;
        } = [];

        protected override Status StatusCore
        {
            get;
            set;
        }

        protected override WriteOptions? WriteOptionsCore
        {
            get;
            set;
        }

        protected override AuthContext AuthContextCore =>
            new("anonymous", new Dictionary<string, List<AuthProperty>>());

        protected override IDictionary<object, object> UserStateCore => this.userState;

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) =>
            throw new NotSupportedException();

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }
}
