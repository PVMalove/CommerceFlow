using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Application.Search;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.IdentityClient;
using ProductsFlow.Catalog.Persistence.SqlServer;
using ProductsFlow.Catalog.Persistence.SqlServer.EventSourcing;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;
using ProductsFlow.Catalog.Persistence.SqlServer.Repositories;
using ProductsFlow.Catalog.ReadModel.Postgres;
using ProductsFlow.Catalog.ReadModel.Postgres.Schema;
using ProductsFlow.Catalog.Search;
using ProductsFlow.Catalog.Storage;
using ProductsFlow.Kernel.Domain.Pagination;
using ProductsFlow.Kernel.Platform.EventSourcing;
using ProductsFlow.Kernel.Platform.Pagination;
using ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Проверяет все инфраструктурные адаптеры Шага 4:
/// MS SQL Server (<c>CatalogSqlServerDbContext</c>, Source-Gen кодек событий, лексикографический T-SQL keyset),
/// выделенную PostgreSQL Read-Model БД (модель с частичными индексами, watermark SQL, 4-sort курсор),
/// OpenSearch (ru/en, scripted upsert, alias swap, <c>_update_by_query</c>),
/// Redis Scrutor-декоратор (Single-Flight Cache Stampede Guard, fail-open, <c>Meter</c>)
/// и MinIO S3 (Magic Bytes, <see cref="PrefixedBoundedReadStream"/>, синхронный CPU <see cref="ValueTask{TResult}"/>).
/// </summary>
public sealed class CatalogStep4InfrastructureTests
{
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-11-24T12:00:00Z");

    /// <summary>
    /// Проверяет EF Core модель MS SQL Server (<c>decimal(18,2)</c>, фильтрованный индекс Outbox, <c>ISJSON</c>),
    /// Source-Gen кодек событий (включая tombstone) и трансляцию keyset-запроса в чистый T-SQL без <c>ValueTuple</c>.
    /// </summary>
    [Fact]
    public void SqlServerModelEventCodecAndLexicographicKeysetTranslateCleanly()
    {
        var dbOptions = new DbContextOptionsBuilder<CatalogSqlServerDbContext>()
            .UseSqlServer("Server=localhost;Database=catalog_test;Trusted_Connection=False;")
            .Options;
        using var context = new CatalogSqlServerDbContext(dbOptions);

        // 1. Проверяем модель EF Core: decimal(18,2), ISJSON и фильтрованный индекс Outbox.
        var productEntity = context.Model.FindEntityType(typeof(SqlServerProductRow))!;
        Assert.Equal("decimal(18,2)", productEntity.FindProperty(nameof(SqlServerProductRow.Price))!.GetColumnType());

        var designModel = context.GetService<IDesignTimeModel>().Model;
        var outboxEntity = designModel.FindEntityType(typeof(SqlServerEventOutboxRow))!;
        var outboxIndexes = outboxEntity.GetIndexes().ToArray();
        Assert.Equal(3, outboxIndexes.Length);
        Assert.Contains(outboxIndexes, idx => idx.GetDatabaseName() == "IX_outbox_messages_unpublished" && idx.GetFilter() == "[published_at] IS NULL");
        Assert.Contains(outboxIndexes, idx => idx.GetDatabaseName() == "IX_outbox_messages_unpublished_age" && idx.GetFilter() == "[published_at] IS NULL");
        Assert.Contains(outboxIndexes, idx => idx.GetDatabaseName() == "IX_outbox_messages_published_retention" && idx.GetFilter() == "[published_at] IS NOT NULL");
        Assert.Contains(outboxEntity.GetCheckConstraints(),
            check => check.Sql.Contains("ISJSON", StringComparison.Ordinal));
        Assert.False(context.Database.HasPendingModelChanges());
        var migrationScript = context.GetService<IMigrator>()
            .GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        Assert.Contains("CREATE TABLE [dbo].[outbox_messages]", migrationScript);
        Assert.Contains("ADD [lease_id] uniqueidentifier NULL", migrationScript);
        Assert.Contains("IX_outbox_messages_published_retention", migrationScript);

        // 2. Проверяем трансляцию keyset-курсора в T-SQL (без Postgres ValueTuple!).
        var listQuery = new SqlServerProductListQuery(context, new CatalogCursorCodec());
        var cursor = new CatalogListCursor(ProductListSortOption.PriceAsc, null, 199.50m, Guid.NewGuid());
        var sql = listQuery.BuildQuery(20, after: cursor, before: null, category: "Phones", minPrice: 100m,
                maxPrice: 500m, sort: ProductListSortOption.PriceAsc)
            .ToQueryString();
        Assert.Contains("TOP(@", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[p].[price] >", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[p].[id] >", sql, StringComparison.OrdinalIgnoreCase);

        // 3. Проверяем Source-Gen кодек событий (создание → обновление → tombstone-удаление).
        var codec = new SqlServerProductEventCodec();
        var product = Product
            .Create(Guid.NewGuid(), "Phone", "Flagship", 999.95m, "Electronics", Guid.NewGuid(), BaseTime).Value;
        Assert.True(product.Update(BaseTime.AddMinutes(1), price: 899.90m).IsSuccess);
        Assert.True(product.MarkDeleted(BaseTime.AddMinutes(2)).IsSuccess);

        var encoded = codec.Encode(product.Changes, product.OwnerId.Value, "00-trace-01");
        Assert.Equal(3, encoded.Count);
        var recorded = encoded.Select((ev, i) => new RecordedEvent(i + 1, ev)).ToArray();
        var restored = codec.Restore(new EventStream(new EventStreamId(Product.AggregateTypeName, product.Id.Value), 3,
            recorded));

        Assert.True(restored.IsDeleted);
        Assert.Equal(3, restored.Version);
        Assert.Equal(3, restored.SearchRevision.Value);
        Assert.Equal(899.90m, restored.Price.Value);
    }

    /// <summary>
    /// Проверяет EF Core модель выделенной PostgreSQL Read-Model БД (4 watermarks, частичные индексы для <c>OnlyInStock</c>/<c>Popular</c>),
    /// атомарные SQL-шаблоны <c>ON CONFLICT ... WHERE watermark &lt; EXCLUDED</c> и 4-sort кодек курсоров.
    /// </summary>
    [Fact]
    public void PostgresReadModelSchemaWatermarksAndFourSortCursorWorkCorrectly()
    {
        var dbOptions = new DbContextOptionsBuilder<CatalogReadModelDbContext>()
            .UseNpgsql("Host=localhost;Database=catalog_read_model;Username=postgres;Password=postgres")
            .Options;
        using var context = new CatalogReadModelDbContext(dbOptions);

        var cardEntity = context.Model.FindEntityType(typeof(CatalogProductCardRow))!;
        Assert.Equal("numeric(18,2)", cardEntity.FindProperty(nameof(CatalogProductCardRow.Price))!.GetColumnType());
        var indexNames = cardEntity.GetIndexes().Select(index => index.GetDatabaseName()).ToArray();
        Assert.Contains("ix_catalog_cards_public_popular", indexNames);
        Assert.Contains("ix_catalog_cards_public_in_stock", indexNames);

        // Проверяем watermark-защиту и поддержку черновика pending при out-of-order Inventory/Order.
        Assert.Contains("ON CONFLICT (product_id) DO UPDATE", CatalogReadModelSql.UpsertCatalogSnapshotSql);
        Assert.Contains("catalog_search_revision < EXCLUDED.catalog_search_revision",
            CatalogReadModelSql.UpsertCatalogSnapshotSql);
        Assert.Contains("'pending'", CatalogReadModelSql.ApplyInventoryStockSql);
        Assert.Contains("inventory_projection_version < EXCLUDED.inventory_projection_version",
            CatalogReadModelSql.ApplyInventoryStockSql);
        Assert.Contains("INSERT INTO catalog_card_sales_events", CatalogReadModelSql.ApplyOrderCompletedSql);

        // Проверяем генерацию SQL для Popular + OnlyInStock + курсор и явные Dapper AS-алиасы.
        Assert.Contains("product_id AS ProductId", CatalogReadModelSql.GetByIdSql);
        Assert.Contains("created_at_utc AS CreatedAtUtc", CatalogReadModelSql.GetByIdSql);
        var listSql = CatalogReadModelSql.BuildListSql(
            new ProductCardListCriteria(20, "Phones", 100m, 500m, OnlyInStock: true,
                CatalogProductCardSortOption.Popular, null),
            hasCursor: true);
        Assert.Contains("total_sold_count AS TotalSoldCount", listSql);
        Assert.Contains("available_stock > 0", listSql);
        Assert.Contains("(total_sold_count, product_id) < (@cursor_sold_count, @cursor_id)", listSql);
        Assert.Contains("ORDER BY total_sold_count DESC, product_id DESC", listSql);

        // Проверяем Dapper DTO-маппинг (Npgsql timestamptz DateTime -> DateTimeOffset UTC и строгий разбор Status).
        var dapperRow = new PostgresCatalogProductCardReader.CatalogProductCardReadRow
        {
            ProductId = Guid.NewGuid(),
            Name = "Phone",
            Description = "Desc",
            Price = 250m,
            Category = "Phones",
            Status = "active",
            CreatedAtUtc = BaseTime.UtcDateTime,
            ImageS3Key = "products/1/image.jpg",
            ImageUpdatedAtUtc = BaseTime.UtcDateTime,
            OwnerId = Guid.NewGuid(),
            OwnerRole = "user",
            OwnerIsActive = true,
            AvailableStock = 5,
            ReservedStock = 1,
            TotalSoldCount = 42,
            LastSoldAtUtc = BaseTime.UtcDateTime,
            CatalogSearchRevision = 3,
            OwnerProjectionVersion = 10,
            InventoryProjectionVersion = 20,
            OrderProjectionVersion = 30
        };
        var mapped = dapperRow.ToRecord();
        Assert.Equal(ProductStatus.Active, mapped.Status);
        Assert.Equal(BaseTime, mapped.CreatedAtUtc);
        Assert.Equal(42L, mapped.TotalSoldCount);
        Assert.Throws<InvalidDataException>(() => new PostgresCatalogProductCardReader.CatalogProductCardReadRow
        {
            Status = "corrupted_status"
        }.ToRecord());

        // Проверяем round-trip курсора для Popular и отказ при смене сортировки.
        var record = new CatalogProductCardRecord(
            Guid.NewGuid(), "Phone", "Desc", 250m, "Phones", ProductStatus.Active, BaseTime,
            null, null, Guid.NewGuid(), "user", true, 5, 0, 42, BaseTime, 1, 1, 1, 1);
        var encoded = CatalogReadModelCursorCodec.Encode(CatalogProductCardSortOption.Popular, record);
        Assert.True(CatalogReadModelCursorCodec.TryDecode(encoded, CatalogProductCardSortOption.Popular,
            out var decoded));
        Assert.Equal(42L, decoded.TotalSoldCount);
        Assert.Equal(record.ProductId, decoded.ProductId);
        Assert.False(CatalogReadModelCursorCodec.TryDecode(encoded, CatalogProductCardSortOption.PriceAsc, out _));
    }

    /// <summary>
    /// Проверяет OpenSearch-адаптер: <c>ru/en</c> multi_match, <c>search_after</c>, <c>external_gte</c> 409/404 идемпотентность,
    /// zero-downtime alias swap и массовый <c>_update_by_query</c> для владельца.
    /// </summary>
    /// <returns>Задача проверки OpenSearch-адаптера.</returns>
    [Fact]
    public async Task OpenSearchAdapterSupportsMultilingualSearchExternalVersioningAndAliasSwapAsync()
    {
        var productId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var requests = new List<(HttpMethod Method, string PathAndQuery, string? Body)>();

        using var handler = new StubHttpMessageHandler(async (request, ct) =>
        {
            var body = request.Content is not null ? await request.Content.ReadAsStringAsync(ct) : null;
            requests.Add((request.Method, request.RequestUri!.PathAndQuery, body));

            if (request.RequestUri.PathAndQuery.EndsWith("/_search", StringComparison.Ordinal))
            {
                var json = $$"""
                             {
                               "hits": {
                                 "hits": [
                                   {
                                     "_source": {
                                       "id": "{{productId:D}}",
                                       "user_id": "{{ownerId:D}}",
                                       "name": "Смартфон",
                                       "description": "Описание",
                                       "category": "phones",
                                       "price": 199.50,
                                       "is_active": true
                                     },
                                     "sort": [5.25, "{{productId:D}}"]
                                   },
                                   {
                                     "_source": {
                                       "id": "{{Guid.NewGuid():D}}",
                                       "user_id": "{{ownerId:D}}",
                                       "name": "Второй",
                                       "description": "Описание",
                                       "category": "phones",
                                       "price": 299.50,
                                       "is_active": true
                                     },
                                     "sort": [4.10, "{{Guid.NewGuid():D}}"]
                                   }
                                 ]
                               }
                             }
                             """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }

            if (request.Method == HttpMethod.Delete)
            {
                return new HttpResponseMessage(HttpStatusCode.Conflict);
            }

            if (request.Method == HttpMethod.Put &&
                request.RequestUri.PathAndQuery.Contains("/_doc/", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.Conflict);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
        });

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://opensearch.local:9200") };
        using var metrics = new CatalogSearchMetrics();
        var options = new StaticOptionsMonitor<CatalogSearchOptions>(new CatalogSearchOptions
        {
            OpenSearchAddress = new Uri("http://opensearch.local:9200"),
            IndexAlias = "catalog-products"
        });
        var search =
            new OpenSearchProductSearch(httpClient, new SearchCursorCodec(), options, metrics, TimeProvider.System);

        // 1. Поиск с ru/en полями и генерацией next_cursor.
        var tenant = Guid.NewGuid();
        var searchCriteria =
            new ProductSearchCriteria("смартфон", "phones", 100m, 500m, SearchSortOption.Relevance, 1, null)
            {
                TenantId = tenant
            };
        var page = await search.SearchAsync(searchCriteria);
        var item = Assert.Single(page.Items);
        Assert.Equal(productId, item.Id);
        Assert.True(page.PageInfo.HasMore);
        Assert.NotNull(page.PageInfo.NextCursor);
        Assert.Contains("name.ru^3", requests[0].Body);
        Assert.Contains("fuzziness", requests[0].Body);
        Assert.Contains($"\"tenant_id\":\"{tenant:D}\"", requests[0].Body);
        Assert.NotEqual(SearchCacheKeyBuilder.Build(searchCriteria),
            SearchCacheKeyBuilder.Build(searchCriteria with { TenantId = Guid.NewGuid() }));

        // 2. Ревизия товара хранится в документе, удаление записывает tombstone.
        var snapshot = new ProductSearchSnapshot(productId, ownerId, "Phone", "Desc", "phones", 100m, true, 5, BaseTime)
        {
            TenantId = tenant
        };
        await search.IndexAsync(snapshot, ownerIsActive: true);
        await search.DeleteAsync(new ProductSearchTombstone(productId, ownerId, 4));
        Assert.Contains(requests, req => req.Method == HttpMethod.Post
                                         && req.PathAndQuery.Contains("/_update/", StringComparison.Ordinal)
                                         && req.Body!.Contains("\"revision\":5", StringComparison.Ordinal)
                                         && req.Body!.Contains($"\"tenant_id\":\"{tenant:D}\"",
                                             StringComparison.Ordinal));
        Assert.Contains(requests, req => req.Method == HttpMethod.Post
                                         && req.PathAndQuery.Contains("/_update/", StringComparison.Ordinal)
                                         && req.Body!.Contains("\"revision\":4", StringComparison.Ordinal)
                                         && req.Body!.Contains("\"is_active\":false", StringComparison.Ordinal));

        // 3. Zero-downtime переиндексация (BeginReindex → IndexRebuild → CompleteReindex) и SetOwnerActive.
        await search.BeginReindexAsync();
        await search.IndexRebuildAsync(snapshot, ownerIsActive: true);
        await search.CompleteReindexAsync();
        await search.SetOwnerActiveAsync(ownerId, isActive: false);
        Assert.Contains(requests,
            req => req.PathAndQuery == "/_aliases" &&
                   req.Body!.Contains("catalog-products-rebuild", StringComparison.Ordinal));
        Assert.Contains(requests,
            req => req.PathAndQuery.Contains("_update_by_query?conflicts=proceed", StringComparison.Ordinal));
    }

    /// <summary>
    /// Проверяет Redis Scrutor-декоратор <see cref="CachedProductSearchReader"/>:
    /// нормализованный SHA-256 ключ, Single-Flight защиту от Cache Stampede (20 параллельных запросов → 1 вызов OpenSearch),
    /// обход кэша при курсоре, fail-open при падении Redis и метрики <see cref="CatalogSearchMetrics"/>.
    /// </summary>
    /// <returns>Задача проверки кэш-декоратора поиска.</returns>
    [Fact]
    public async Task RedisSearchDecoratorProtectsAgainstCacheStampedeAndFailsOpenAsync()
    {
        var cacheMetrics = new List<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == CatalogSearchMetrics.MeterName
                && instrument.Name == "catalog.search.cache.requests")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "result" && tag.Value is string value)
                {
                    cacheMetrics.Add(value);
                }
            }
        });
        listener.Start();

        var inner = new CountingSearchReader();
        var cacheStore = new InMemorySearchCacheStore();
        await using var provider = new ServiceCollection()
            .AddLogging()
            .AddSingleton<CatalogSearchMetrics>()
            .AddSingleton<SearchSingleFlightCoordinator>()
            .AddSingleton<ISearchCacheStore>(cacheStore)
            .AddSingleton<IProductSearchReader>(inner)
            .AddOptions<CatalogSearchOptions>()
            .Configure(o =>
            {
                o.OpenSearchAddress = new Uri("http://opensearch.local:9200");
                o.FirstPageCacheTtlSeconds = 60;
            })
            .Services
            .Decorate<IProductSearchReader, CachedProductSearchReader>()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var reader = provider.GetRequiredService<IProductSearchReader>();
        var firstCriteria = new ProductSearchCriteria("  Phone ", " ELECTRONICS ", null, null,
            SearchSortOption.Relevance, 20, null);
        var normalizedCriteria =
            new ProductSearchCriteria("phone", "electronics", null, null, SearchSortOption.Relevance, 20, null);

        // 1. Одинаковый канонический SHA-256 ключ при разном регистре и пробелах.
        Assert.Equal(SearchCacheKeyBuilder.Build(firstCriteria), SearchCacheKeyBuilder.Build(normalizedCriteria));

        // 2. Single-Flight Cache Stampede Guard: 20 одновременных промахов → ровно 1 вызов OpenSearch!
        var tasks = Enumerable.Range(0, 20).Select(_ => reader.SearchAsync(firstCriteria)).ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.All(results, page => Assert.Single(page.Items));
        Assert.Equal(1, inner.Calls);

        // 3. Повторный запрос с другим регистром бьёт в кэш (hit, 0 новых вызовов OpenSearch).
        var cached = await reader.SearchAsync(normalizedCriteria);
        Assert.Single(cached.Items);
        Assert.Equal(1, inner.Calls);
        Assert.Contains("hit", cacheMetrics);

        // 4. Запрос с курсором всегда обходит кэш (bypass).
        var withCursor = firstCriteria with
        {
            Cursor = new SearchCursor(SearchSortOption.Relevance, 1.5, Guid.NewGuid())
        };
        await reader.SearchAsync(withCursor);
        Assert.Equal(2, inner.Calls);
        Assert.Contains("bypass", cacheMetrics);

        // 5. Fail-open при падении Redis: поиск продолжает работать напрямую через OpenSearch!
        cacheStore.FailReads = true;
        var failOpen = await reader.SearchAsync(firstCriteria);
        Assert.Single(failOpen.Items);
        Assert.Equal(3, inner.Calls);
        Assert.Contains("error", cacheMetrics);
    }

    /// <summary>
    /// Проверяет безопасность и zero-LOH работу <see cref="Catalog.Storage"/>:
    /// проверку magic bytes (JPEG/PNG/WebP), отклонение поддельного MIME-типа, защиту от подмены <c>Content-Length</c>
    /// через <see cref="PrefixedBoundedReadStream"/> на non-seekable потоке и синхронную CPU-подпись <see cref="ValueTask{TResult}"/>.
    /// </summary>
    /// <returns>Задача проверки MinIO/S3-адаптера.</returns>
    [Fact]
    public async Task StorageValidatesMagicBytesEnforcesStreamLimitAndSignsPresignedUrlSynchronouslyAsync()
    {
        // 1. Валидные сигнатуры JPEG, PNG и WebP проходят проверку magic bytes даже на non-seekable потоке.
        byte[] jpegPayload = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0xAA, 0xBB];
        using (var nonSeekable = new NonSeekableStream(jpegPayload))
        await using (var wrapped =
                     await ImageHeaderValidator.ValidateAndWrapAsync(nonSeekable, "image/jpeg", jpegPayload.Length,
                         1024))
        {
            using var copy = new MemoryStream();
            await wrapped.CopyToAsync(copy);
            Assert.Equal(jpegPayload, copy.ToArray());
        }

        byte[] pngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
        Assert.True(ImageHeaderValidator.MatchesMagicBytes(pngHeader, ImageContentType.Png));
        byte[] webpHeader = [0x52, 0x49, 0x46, 0x46, 0x12, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50];
        Assert.True(ImageHeaderValidator.MatchesMagicBytes(webpHeader, ImageContentType.Webp));

        // 2. Исполняемый файл/скрипт, притворяющийся image/jpeg, немедленно отклоняется!
        byte[] spoofedExe = Encoding.ASCII.GetBytes("MZ\x90\x00not-a-jpeg-file");
        using (var fakeStream = new NonSeekableStream(spoofedExe))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ImageHeaderValidator.ValidateAndWrapAsync(fakeStream, "image/jpeg", spoofedExe.Length, 1024));
        }

        // 3. Подмена Content-Length (заявлено 14 байт, а в потоке больше лимита) пресекается PrefixedBoundedReadStream.
        byte[] oversizedJpeg = [0xFF, 0xD8, 0xFF, .. new byte[100]];
        using (var spoofedLength = new NonSeekableStream(oversizedJpeg))
        await using (var bounded =
                     await ImageHeaderValidator.ValidateAndWrapAsync(spoofedLength, "image/jpeg", 14, maxBytes: 32))
        {
            using var sink = new MemoryStream();
            await Assert.ThrowsAsync<InvalidDataException>(() => bounded.CopyToAsync(sink));
        }

        // 4. Реальный DI MinioProductImageStorage: синхронная CPU-подпись ValueTask<string> на PublicEndpoint (0 сети!).
        await using var provider = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddCatalogStorage(configureOptions: options =>
            {
                options.Endpoint = new Uri("http://minio-internal:9000");
                options.PublicEndpoint = new Uri("https://cdn.productsflow.local");
                options.BucketName = "catalog-images";
                options.AccessKey = "test-access-key";
                options.SecretKey = "test-secret-key";
                options.PresignedUrlTtlSeconds = 300;
            })
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var urlBuilder = provider.GetRequiredService<IProductImageUrlBuilder>();
        var valueTask = urlBuilder.BuildPresignedUrlAsync("catalog-images", "products/123/image");
        Assert.True(valueTask.IsCompletedSuccessfully);
        var url = await valueTask;
        Assert.StartsWith("https://cdn.productsflow.local/catalog-images/products/123/image", url,
            StringComparison.Ordinal);
        Assert.Contains("X-Amz-Signature=", url, StringComparison.Ordinal);
    }

    /// <summary>
    /// Проверяет сборку полного DI-графа всех инфраструктурных модулей Шага 4 с <c>ValidateOnBuild = true</c>
    /// (MS SQL Server + PostgreSQL Read-Model + OpenSearch + MinIO + IdentityClient).
    /// </summary>
    /// <returns>Задача проверки корректности DI-композиции.</returns>
    [Fact]
    public async Task AllStep4InfrastructureModulesValidateOnBuildTogetherAsync()
    {
        var configuration = new ConfigurationBuilder().Build();
        await using var provider = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddCatalogApplication()
            .AddCatalogSqlServerPersistence(configureOptions: o =>
                o.ConnectionString =
                    "Server=localhost;Database=catalog_write;User Id=sa;Password=Test1234!;Encrypt=False")
            .AddCatalogReadModelPostgres(configureOptions: o =>
                o.ConnectionString = "Host=localhost;Database=catalog_read_model;Username=postgres;Password=postgres")
            .AddCatalogSearch(
                configureOptions: o => o.OpenSearchAddress = new Uri("http://opensearch.local:9200"),
                enableRedisCache: false)
            .AddCatalogStorage(configureOptions: o =>
            {
                o.Endpoint = new Uri("http://minio-internal:9000");
                o.PublicEndpoint = new Uri("https://cdn.productsflow.local");
                o.BucketName = "catalog-images";
                o.AccessKey = "key";
                o.SecretKey = "secret";
            })
            .AddCatalogIdentityClient(new Uri("http://identity.local:8080"))
            .Services
            .AddCatalogImageUseCases()
            .AddCatalogSearchUseCases()
            .AddCatalogReadModelUseCases()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        Assert.NotNull(provider.GetRequiredService<ICatalogProductCardReader>());
        Assert.NotNull(provider.GetRequiredService<ICatalogProductCardProjector>());
        Assert.NotNull(provider.GetRequiredService<IProductSearchReader>());
        Assert.NotNull(provider.GetRequiredService<IProductSearchReindexer>());
        Assert.NotNull(provider.GetRequiredService<IProductImageStorage>());
        Assert.NotNull(provider.GetRequiredService<IProductImageUrlBuilder>());
    }

    /// <summary>
    /// Проверяет рефакторинг <see cref="ProductsFlow.Catalog.IdentityClient"/>:
    /// метрики <see cref="CatalogIdentityClientMetrics"/> (<c>ok</c>/<c>denied</c>/<c>unavailable</c>),
    /// zero-alloc проверку токена и регистрацию через секцию конфигурации с <c>PooledConnectionLifetimeSeconds</c>.
    /// </summary>
    /// <returns>Задача проверки Identity-клиента.</returns>
    [Fact]
    public async Task RefactoredIdentityClientRecordsMetricsAndValidatesOptionsOnBuildAsync()
    {
        var outcomes = new List<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == CatalogIdentityClientMetrics.MeterName
                && instrument.Name == "catalog.identity.requests")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "outcome" && tag.Value is string value)
                {
                    outcomes.Add(value);
                }
            }
        });
        listener.Start();

        var userId = Guid.NewGuid();
        var nextStatus = HttpStatusCode.OK;
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddCatalogIdentityClient(
                sectionName: CatalogIdentityClientOptions.SectionName,
                configureOptions: options =>
                {
                    options.BaseAddress = new Uri("https://identity.local");
                    options.TimeoutSeconds = 3;
                    options.PooledConnectionLifetimeSeconds = 90;
                    options.CacheTtlSeconds = 0;
                })
            .ConfigurePrimaryHttpMessageHandler(() => new StubHttpMessageHandler((_, _) =>
            {
                if (nextStatus != HttpStatusCode.OK)
                {
                    return Task.FromResult(new HttpResponseMessage(nextStatus));
                }

                var payload = $"{{\"data\":{{\"id\":\"{userId:D}\",\"role\":\"admin\",\"is_active\":true}}}}";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                });
            }));

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var gateway = provider.GetRequiredService<IIdentityGateway>();

        var ok = await gateway.FetchCurrentUserAsync("valid-token");
        Assert.True(ok.IsSuccess);
        Assert.Equal("admin", ok.Value.Role);

        var denied = await gateway.FetchCurrentUserAsync("bad token");
        Assert.True(denied.IsFailure);
        Assert.Equal("PRODUCT_ACCESS_DENIED", denied.Error.Code);

        nextStatus = HttpStatusCode.ServiceUnavailable;
        var unavailable = await gateway.FetchCurrentUserAsync("valid-token");
        Assert.True(unavailable.IsFailure);
        Assert.Equal("IDENTITY_UNAVAILABLE", unavailable.Error.Code);

        Assert.Contains("ok", outcomes);
        Assert.Contains("denied", outcomes);
        Assert.Contains("unavailable", outcomes);
    }

    /// <summary>
    /// Проверяет рефакторинг переходного <see cref="ProductsFlow.Catalog.Infrastructure"/>:
    /// пулируемый <see cref="IDbContextFactory{TContext}"/>, узкий <see cref="ProductsFlow.Catalog.Domain.Repositories.IProductImageReader"/>
    /// и stateless Source-Gen <see cref="ProductsFlow.Catalog.Infrastructure.EventSourcing.ProductEventCodec"/>.
    /// </summary>
    /// <returns>Задача проверки DI-графа переходного PostgreSQL-адаптера.</returns>
    [Fact]
    public async Task RefactoredTransitionalPostgresInfrastructureUsesPooledFactoryAndNarrowImageReaderAsync()
    {
        await using var provider = new ServiceCollection()
            .AddCatalogApplication()
            .AddCatalogInfrastructure(
                "Host=localhost;Database=catalog_transitional;Username=postgres;Password=postgres")
            .AddCatalogIdentityClient(new Uri("http://identity.local:8080"))
            .Services
            .BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

        Assert.NotNull(provider
            .GetRequiredService<IDbContextFactory<ProductsFlow.Catalog.Infrastructure.Persistence.CatalogDbContext>>());
        Assert.NotNull(provider.GetRequiredService<ProductsFlow.Catalog.Domain.Repositories.IProductImageReader>());
        Assert.NotNull(provider.GetRequiredService<ProductsFlow.Catalog.Domain.UnitOfWork.ICatalogUnitOfWorkFactory>());

        // Проверяем, что контекст из пулируемой фабрики создаётся и возвращается в пул без ошибки OnConfiguring.
        await using var pooledContext = await provider
            .GetRequiredService<IDbContextFactory<ProductsFlow.Catalog.Infrastructure.Persistence.CatalogDbContext>>()
            .CreateDbContextAsync();
        Assert.NotNull(pooledContext.Model);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return responder(request, cancellationToken);
        }
    }

    private sealed class CountingSearchReader : IProductSearchReader
    {
        private int calls;
        internal int Calls => Volatile.Read(ref this.calls);

        public async Task<Page<ProductView>> SearchAsync(
            ProductSearchCriteria criteria,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref this.calls);
            await Task.Delay(35, cancellationToken);
            var item = new ProductView(Guid.NewGuid(), "Phone", "Desc", 100m, "electronics", Guid.NewGuid(), true);
            return new Page<ProductView>([item], new PageInfo(null, null, false, false));
        }
    }

    private sealed class InMemorySearchCacheStore : ISearchCacheStore
    {
        private readonly Dictionary<string, string> store = new(StringComparer.Ordinal);

        internal bool FailReads
        {
            get;
            set;
        }

        public Task<string?> GetStringAsync(string key, CancellationToken cancellationToken = default)
        {
            if (FailReads)
            {
                throw new TimeoutException("Simulated Redis timeout");
            }

            lock (this.store)
            {
                return Task.FromResult(this.store.TryGetValue(key, out var value) ? value : null);
            }
        }

        public Task SetStringAsync(string key, string payload, TimeSpan ttl,
            CancellationToken cancellationToken = default)
        {
            lock (this.store)
            {
                this.store[key] = payload;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class NonSeekableStream(byte[] data) : Stream
    {
        private int position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => this.position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var available = Math.Min(count, data.Length - this.position);
            if (available <= 0)
            {
                return 0;
            }

            Buffer.BlockCopy(data, this.position, buffer, offset, available);
            this.position += available;
            return available;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
