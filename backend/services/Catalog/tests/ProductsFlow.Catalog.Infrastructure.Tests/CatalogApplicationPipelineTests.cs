using System.Diagnostics.Metrics;
using System.Text;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Decorators;
using ProductsFlow.Catalog.Application.Images;
using ProductsFlow.Catalog.Application.Images.Commands;
using ProductsFlow.Catalog.Application.Images.Queries;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Commands;
using ProductsFlow.Catalog.Application.Products.Queries;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Application.ReadModels.Projections;
using ProductsFlow.Catalog.Application.ReadModels.Queries;
using ProductsFlow.Catalog.Application.Search;
using ProductsFlow.Catalog.Application.Search.Queries;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.Entities;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Domain.Pagination;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Проверяет 3-слойный конвейер декораторов Scrutor (<c>Logging → Metrics → Validation → Handler</c>),
/// zero-alloc кодек <see cref="SearchCursorCodec"/>, потоковую работу с изображениями (<see cref="Stream"/> + <see cref="ValueTask{TResult}"/>),
/// поиск с узкими интерфейсами (ISP) и кросс-сервисные запросы выделенной PostgreSQL Read-Model БД.
/// </summary>
public sealed class CatalogApplicationPipelineTests
{
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-11-23T12:00:00Z");

    /// <summary>
    /// Проверяет, что <c>ValidationDecorator</c> отсекает невалидный запрос до обращения к БД,
    /// а <c>MetricsDecorator</c> фиксирует метрику <c>catalog.cqrs.requests</c> с низкокардинальными тегами.
    /// </summary>
    /// <returns>Задача проверки пайплайна декораторов.</returns>
    [Fact]
    public async Task DecoratorPipelineValidatesBeforeDatabaseAndRecordsLowCardinalityMetricsAsync()
    {
        var recordedTags = new List<Dictionary<string, object?>>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == CatalogApplicationMetrics.MeterName
                && instrument.Name == "catalog.cqrs.requests")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var snapshot = new Dictionary<string, object?>();
            foreach (var tag in tags)
            {
                snapshot[tag.Key] = tag.Value;
            }

            recordedTags.Add(snapshot);
        });
        listener.Start();

        var uowFactory = new StubCatalogUnitOfWorkFactory();
        var identity = new StubIdentityGateway();
        await using var provider = new ServiceCollection()
            .AddSingleton<ICatalogUnitOfWorkFactory>(uowFactory)
            .AddSingleton<IIdentityGateway>(identity)
            .AddCatalogApplication()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var handler = provider.GetRequiredService<IQueryHandler<GetCheckoutQuoteQuery, CheckoutQuoteView>>();
        var actor = new CatalogActor(Guid.NewGuid(), "token");

        var result = await handler.Handle(new GetCheckoutQuoteQuery(Guid.NewGuid(), 0, actor), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("invalid_quantity", result.Error.Code);
        Assert.Equal(0, uowFactory.BeginCalls);
        Assert.Contains(recordedTags, tags =>
            Equals(tags["handler"], nameof(GetCheckoutQuoteQuery))
            && Equals(tags["kind"], "query")
            && Equals(tags["outcome"], "failure")
            && Equals(tags["error_type"], ErrorType.Validation.ToString()));
    }

    /// <summary>
    /// Проверяет, что <see cref="GetCheckoutQuotesBatchQueryHandler"/> загружает товары и владельцев
    /// одним батчем в одной транзакции без N+1 и возвращает котировки в исходном порядке.
    /// </summary>
    /// <returns>Задача проверки пакетного запроса котировок.</returns>
    [Fact]
    public async Task CheckoutQuotesBatchLoadsProductsAndOwnersInSingleTransactionWithoutNPlusOneAsync()
    {
        var ownerId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var p1 = Product.Create(Guid.NewGuid(), "Phone", "Flagship", 199.50m, "Electronics", ownerId, now).Value.Snapshot();
        var p2 = Product.Create(Guid.NewGuid(), "Case", "Silicone", 15.00m, "Accessories", ownerId, now).Value.Snapshot();

        var batchFactory = new BatchQuoteUnitOfWorkFactory([p1, p2], [new OwnerSnapshot(ownerId, "user", true, 1)]);
        await using var provider = new ServiceCollection()
            .AddSingleton<ICatalogUnitOfWorkFactory>(batchFactory)
            .AddSingleton<IIdentityGateway>(new StubIdentityGateway())
            .AddCatalogApplication()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var handler = provider.GetRequiredService<IQueryHandler<GetCheckoutQuotesBatchQuery, IReadOnlyList<CheckoutQuoteView>>>();
        var actor = new CatalogActor(Guid.NewGuid(), "token");

        var result = await handler.Handle(
            new GetCheckoutQuotesBatchQuery(
                [new CheckoutQuoteBatchItem(p2.Id.Value, 3), new CheckoutQuoteBatchItem(p1.Id.Value, 2)],
                actor),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, batchFactory.BeginCalls);
        Assert.Equal(1, batchFactory.ProductBatchCalls);
        Assert.Equal(0, batchFactory.ProductSingleCalls);
        Assert.Equal(1, batchFactory.OwnerBatchCalls);
        Assert.Equal(0, batchFactory.OwnerSingleCalls);
        Assert.Equal(2, result.Value.Count);
        Assert.Equal(p2.Id.Value, result.Value[0].ProductId);
        Assert.Equal(1500, result.Value[0].UnitPriceKopecks);
        Assert.Equal(3, result.Value[0].Quantity);
        Assert.Equal(p1.Id.Value, result.Value[1].ProductId);
        Assert.Equal(19950, result.Value[1].UnitPriceKopecks);
        Assert.Equal(2, result.Value[1].Quantity);
    }

    /// <summary>
    /// Проверяет, что <see cref="CreateProductCommandValidator"/> на базе FluentValidation делегирует проверку
    /// фабрикам доменных Value Objects (<c>MustBeValueObject</c>), агрегирует все ошибки в <see cref="DomainErrorList"/>
    /// и отсекает невалидную команду до обращения к БД и Identity.
    /// </summary>
    /// <returns>Задача проверки FluentValidation + Value Objects.</returns>
    [Fact]
    public async Task FluentValidationDelegatesToValueObjectsAndAggregatesErrorsBeforeDatabaseAsync()
    {
        var uowFactory = new StubCatalogUnitOfWorkFactory();
        var identity = new StubIdentityGateway();
        await using var provider = new ServiceCollection()
            .AddSingleton<ICatalogUnitOfWorkFactory>(uowFactory)
            .AddSingleton<IIdentityGateway>(identity)
            .AddCatalogApplication()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var create = provider.GetRequiredService<ICommandHandler<CreateProductCommand, ProductView>>();
        var actor = new CatalogActor(Guid.NewGuid(), "owner-token");

        var result = await create.Handle(
            new CreateProductCommand(actor, "ab", "desc", -10m, "x"),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        var list = Assert.IsType<DomainErrorList>(result.Error);
        Assert.Equal(["invalid_name", "invalid_category", "invalid_price"],
            list.Errors.Select(error => error.Code).ToArray());
        Assert.Equal(0, uowFactory.BeginCalls);
        Assert.Equal(0, identity.Calls);
    }

    /// <summary>
    /// Проверяет кодирование, декодирование и выбор сортировки по умолчанию в <see cref="SearchCursorCodec"/>.
    /// </summary>
    [Fact]
    public void SearchCursorCodecRoundTripsAndValidatesSort()
    {
        var codec = new SearchCursorCodec();
        Assert.Equal(SearchSortOption.Relevance, SearchCursorCodec.ResolveSort("phone", null));
        Assert.Equal(SearchSortOption.Newest, SearchCursorCodec.ResolveSort("   ", null));
        Assert.Equal(SearchSortOption.PriceAsc, SearchCursorCodec.ResolveSort("phone", SearchSortOption.PriceAsc));

        var cursor = new SearchCursor(SearchSortOption.Relevance, 4.75d, Guid.NewGuid());
        var encoded = codec.Encode(cursor);
        var decoded = codec.Decode(encoded, SearchSortOption.Relevance);

        Assert.True(decoded.IsSuccess);
        Assert.Equal(cursor, decoded.Value);
        Assert.Equal("PRODUCT_SEARCH_INVALID_CURSOR", codec.Decode(encoded, SearchSortOption.Newest).Error.Code);
        Assert.Equal("PRODUCT_SEARCH_INVALID_CURSOR",
            codec.Decode("not-valid!!!", SearchSortOption.Relevance).Error.Code);
    }

    /// <summary>
    /// Проверяет загрузку изображения потоком (<see cref="Stream"/>), отказ по валидатору до S3/БД,
    /// сохранение <c>seed/</c>-объекта при замене и выдачу presigned URL через <see cref="ValueTask{TResult}"/>.
    /// </summary>
    /// <returns>Задача проверки сценариев изображений.</returns>
    [Fact]
    public async Task ImageUseCasesStreamWithoutLohPreserveSeedObjectsAndSignViaValueTaskAsync()
    {
        var ownerId = OwnerId.Create(Guid.NewGuid()).Value;
        var product = Product.Create(Guid.NewGuid(), "Laptop", "Pro", 1500m, "Computers", ownerId.Value, BaseTime)
            .Value;
        var seedImage = ProductImage.Create(
            product.Id,
            "seed/default.png",
            ImageContentType.Png,
            ImageSizeBytes.Create(256).Value,
            BaseTime,
            BaseTime).Value;

        var uowFactory = new StubCatalogUnitOfWorkFactory(product, seedImage);
        var storage = new StubImageStorage();
        var identity = new StubIdentityGateway();

        await using var provider = new ServiceCollection()
            .AddSingleton<ICatalogUnitOfWorkFactory>(uowFactory)
            .AddSingleton<IIdentityGateway>(identity)
            .AddSingleton<IProductImageStorage>(storage)
            .AddSingleton<IProductImageUrlBuilder>(storage)
            .AddCatalogApplication()
            .AddCatalogImageUseCases(options =>
            {
                options.BucketName = "catalog-bucket";
                options.SeedKeyPrefix = "seed/";
            })
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var upsert =
            provider.GetRequiredService<ICommandHandler<UpsertProductImageCommand, ProductImageMutationView>>();
        var getImage = provider.GetRequiredService<IQueryHandler<GetProductImageQuery, ProductImageView>>();
        var deleteImage = provider.GetRequiredService<ICommandHandler<DeleteProductImageCommand>>();
        var actor = new CatalogActor(ownerId.Value, "owner-token");

        // 1. Валидатор отклоняет неподдерживаемый MIME-тип до обращения к БД и S3.
        await using (var gifStream = new MemoryStream(Encoding.UTF8.GetBytes("GIF89a")))
        {
            var badType = await upsert.Handle(
                new UpsertProductImageCommand(product.Id.Value, actor, gifStream, gifStream.Length, "image/gif"),
                CancellationToken.None);
            Assert.Equal("PRODUCT_IMAGE_UNSUPPORTED_MEDIA_TYPE", badType.Error.Code);
            Assert.Equal(0, storage.PutCalls);
            Assert.Equal(0, uowFactory.BeginCalls);
        }

        // 2. Успешная потоковая загрузка заменяет seed-ключ, НЕ удаляя общий seed-объект в S3.
        await using (var webpStream = new MemoryStream(new byte[] { 1, 2, 3, 4, 5 }))
        {
            var uploaded = await upsert.Handle(
                new UpsertProductImageCommand(product.Id.Value, actor, webpStream, webpStream.Length, "image/webp"),
                CancellationToken.None);
            Assert.True(uploaded.IsSuccess);
            Assert.True(uploaded.Value.Replaced);
            Assert.Equal(1, storage.PutCalls);
            Assert.Empty(storage.DeletedKeys);
        }

        // 3. Получение подписанной ссылки (ValueTask<string>) для владельца.
        var fetched = await getImage.Handle(new GetProductImageQuery(product.Id.Value, actor), CancellationToken.None);
        Assert.True(fetched.IsSuccess);
        var key = uowFactory.StoredImage?.S3Key;
        Assert.NotNull(key);
        Assert.StartsWith($"products/{product.Id.Value}/", key, StringComparison.Ordinal);
        Assert.Contains($"catalog-bucket/{key}", fetched.Value.ImageUrl);

        // 4. Удаление собственного (не seed/) изображения удаляет объект из S3.
        var deleted = await deleteImage.Handle(new DeleteProductImageCommand(product.Id.Value, actor),
            CancellationToken.None);
        Assert.True(deleted.IsSuccess);
        Assert.Equal(key, Assert.Single(storage.DeletedKeys));
    }

    /// <summary>
    /// Проверяет поиск через узкие ISP-интерфейсы (<see cref="IProductSearchReader"/> + <see cref="IProductImageReader"/>)
    /// и батчевое обогащение URL без проблемы N+1.
    /// </summary>
    /// <returns>Задача проверки поиска и батчевого обогащения картинок.</returns>
    [Fact]
    public async Task SearchProductsUsesNarrowReadersAndBatchesImageUrlLookupAsync()
    {
        var firstId = ProductId.NewId();
        var secondId = ProductId.NewId();
        var ownerId = Guid.NewGuid();
        var searchReader = new StubProductSearchReader(
        [
            new ProductView(firstId.Value, "Phone A", "Desc", 100m, "Phones", ownerId, true),
            new ProductView(secondId.Value, "Phone B", "Desc", 200m, "Phones", ownerId, true)
        ]);
        var imageReader = new StubProductImageReader(
            new Dictionary<ProductId, ProductImage>
            {
                [firstId] = ProductImage.Create(
                    firstId,
                    $"products/{firstId.Value}/image",
                    ImageContentType.Jpeg,
                    ImageSizeBytes.Create(1024).Value,
                    BaseTime,
                    BaseTime).Value
            });
        var storage = new StubImageStorage();

        await using var provider = new ServiceCollection()
            .AddSingleton<IProductSearchReader>(searchReader)
            .AddSingleton<IProductImageReader>(imageReader)
            .AddSingleton<IProductImageUrlBuilder>(storage)
            .AddCatalogSearchUseCases(options => options.BucketName = "catalog-bucket")
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var search = provider.GetRequiredService<IQueryHandler<SearchProductsQuery, Page<ProductView>>>();
        var result = await search.Handle(new SearchProductsQuery(Query: "Phone", Limit: 10), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, imageReader.BatchCalls);
        Assert.Equal(2, result.Value.Items.Count);
        Assert.NotNull(result.Value.Items[0].ImageUrl);
        Assert.Null(result.Value.Items[1].ImageUrl);
    }

    /// <summary>
    /// Проверяет чтение и проекцию кросс-сервисных карточек (<c>Catalog</c> + <c>Identity</c> + <c>Inventory</c> + <c>Order</c>)
    /// в выделенной PostgreSQL Read-Model БД с нулевым количеством HTTP-запросов на публичном чтении.
    /// </summary>
    /// <returns>Задача проверки Read-Model запросов и проекторов.</returns>
    [Fact]
    public async Task CrossServiceReadModelServesEnrichedCardsWithoutHttpCallsAsync()
    {
        var productId = ProductId.NewId();
        var ownerId = OwnerId.Create(Guid.NewGuid()).Value;
        var cardRecord = new CatalogProductCardRecord(
            productId.Value,
            "Mechanical Keyboard",
            "Hot-swap switches",
            149.90m,
            "Peripherals",
            ProductStatus.Active,
            BaseTime,
            $"products/{productId.Value}/image",
            BaseTime,
            ownerId.Value,
            "user",
            OwnerIsActive: true,
            AvailableStock: 12,
            ReservedStock: 2,
            TotalSoldCount: 25,
            LastSoldAtUtc: BaseTime.AddHours(2),
            CatalogSearchRevision: 3,
            OwnerProjectionVersion: 10,
            InventoryProjectionVersion: 7,
            OrderProjectionVersion: 15);

        var cardStore = new StubProductCardStore(cardRecord);
        var identity = new StubIdentityGateway();
        var storage = new StubImageStorage();

        await using var provider = new ServiceCollection()
            .AddSingleton<ICatalogProductCardReader>(cardStore)
            .AddSingleton<ICatalogProductCardProjector>(cardStore)
            .AddSingleton<IIdentityGateway>(identity)
            .AddSingleton<IProductImageUrlBuilder>(storage)
            .AddCatalogReadModelUseCases(options => options.BucketName = "catalog-bucket")
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var getCard = provider.GetRequiredService<IQueryHandler<GetProductCardQuery, CatalogProductCardView>>();
        var listCards =
            provider.GetRequiredService<IQueryHandler<ListProductCardsQuery, Page<CatalogProductCardView>>>();
        var projectStock = provider.GetRequiredService<ICommandHandler<ProjectInventoryStockCommand>>();
        var projectSales = provider.GetRequiredService<ICommandHandler<ProjectOrderSalesCommand>>();

        // 1. Публичное чтение карточки возвращает данные 4 сервисов за 1 запрос к Read DB и 0 HTTP-вызовов.
        var cardResult =
            await getCard.Handle(new GetProductCardQuery(productId.Value, Actor: null), CancellationToken.None);
        Assert.True(cardResult.IsSuccess);
        Assert.Equal(0, identity.Calls);
        Assert.Equal(12, cardResult.Value.AvailableStock);
        Assert.True(cardResult.Value.IsInStock);
        Assert.Equal(25, cardResult.Value.TotalSoldCount);
        Assert.True(cardResult.Value.IsBestseller);
        Assert.NotNull(cardResult.Value.ImageUrl);

        // 2. Проекции из Inventory и Order обновляют Read-Model БД по версиям.
        Assert.True((await projectStock.Handle(new ProjectInventoryStockCommand(productId.Value, 5, 1, 8),
            CancellationToken.None)).IsSuccess);
        Assert.True((await projectSales.Handle(
                new ProjectOrderSalesCommand(productId.Value, 3, BaseTime.AddHours(3), 16), CancellationToken.None))
            .IsSuccess);

        var listed = await listCards.Handle(
            new ListProductCardsQuery(Limit: 10, OnlyInStock: true, Sort: CatalogProductCardSortOption.Popular),
            CancellationToken.None);
        Assert.True(listed.IsSuccess);
        var updatedCard = Assert.Single(listed.Value.Items);
        Assert.Equal(5, updatedCard.AvailableStock);
        Assert.Equal(28, updatedCard.TotalSoldCount);

        // 3. Валидатор отклоняет minPrice > maxPrice до обращения к Read DB.
        var invalidRange = await listCards.Handle(
            new ListProductCardsQuery(Limit: 10, MinPrice: 500m, MaxPrice: 100m),
            CancellationToken.None);
        Assert.Equal("PRODUCT_LIST_INVALID_PRICE_RANGE", invalidRange.Error.Code);
    }

    private sealed class StubIdentityGateway : IIdentityGateway
    {
        internal int Calls
        {
            get;
            private set;
        }

        public Task<Result<IdentityUser, DomainError>> FetchCurrentUserAsync(
            string token,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Result.Failure<IdentityUser, DomainError>(
                DomainError.Failure("IDENTITY_UNAVAILABLE", "stub")));
        }
    }

    private sealed class StubImageStorage : IProductImageStorage
    {
        internal int PutCalls
        {
            get;
            private set;
        }

        internal List<string> DeletedKeys
        {
            get;
        } = [];

        public ValueTask<string> BuildPresignedUrlAsync(
            string bucketName,
            string s3Key,
            TimeSpan? expiresIn = null,
            CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult($"https://cdn.local/{bucketName}/{s3Key}?signed=1");
        }

        public Task PutObjectAsync(
            string bucketName,
            string s3Key,
            Stream content,
            string contentType,
            long contentLength,
            CancellationToken cancellationToken = default)
        {
            PutCalls++;
            return Task.CompletedTask;
        }

        public Task DeleteObjectAsync(
            string bucketName,
            string s3Key,
            CancellationToken cancellationToken = default)
        {
            DeletedKeys.Add(s3Key);
            return Task.CompletedTask;
        }
    }

    private sealed class StubProductSearchReader(IReadOnlyList<ProductView> items) : IProductSearchReader
    {
        public Task<Page<ProductView>> SearchAsync(
            ProductSearchCriteria criteria,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new Page<ProductView>(items, new PageInfo(null, null, false, false)));
        }
    }

    private sealed class StubProductImageReader(IReadOnlyDictionary<ProductId, ProductImage> images)
        : IProductImageReader
    {
        internal int BatchCalls
        {
            get;
            private set;
        }

        public Task<ProductImage?> GetProductImageAsync(ProductId productId,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(images.TryGetValue(productId, out var image) ? image : null);
        }

        public Task<IReadOnlyDictionary<ProductId, ProductImage>> GetProductImagesByIdsAsync(
            IReadOnlyList<ProductId> productIds,
            CancellationToken cancellationToken = default)
        {
            BatchCalls++;
            return Task.FromResult(images);
        }
    }

    private sealed class StubProductCardStore(CatalogProductCardRecord initial)
        : ICatalogProductCardReader, ICatalogProductCardProjector
    {
        private CatalogProductCardRecord current = initial;

        public Task<CatalogProductCardRecord?> GetByIdAsync(ProductId productId,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<CatalogProductCardRecord?>(this.current.ProductId == productId.Value
                ? this.current
                : null);
        }

        public Task<Page<CatalogProductCardRecord>> ListAsync(
            ProductCardListCriteria criteria,
            CancellationToken cancellationToken = default)
        {
            var items = (!criteria.OnlyInStock || this.current.IsInStock)
                ? new[] { this.current }
                : Array.Empty<CatalogProductCardRecord>();
            return Task.FromResult(new Page<CatalogProductCardRecord>(items, new PageInfo(null, null, false, false)));
        }

        public Task<bool> UpsertCatalogSnapshotAsync(ProductState snapshot,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(true);
        }

        public Task<bool> MarkDeletedAsync(ProductId productId, SearchRevision searchRevision,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(true);
        }

        public Task ApplyImageMetadataAsync(ProductId productId, string? imageS3Key, DateTimeOffset? imageUpdatedAtUtc,
            CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<int> ApplyOwnerStateAsync(OwnerId ownerId, string? role, bool? isActive, long outboxVersion,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(1);
        }

        public Task<bool> ApplyInventoryStockAsync(ProductId productId, int availableStock, int reservedStock,
            long inventoryVersion, CancellationToken cancellationToken = default)
        {
            if (inventoryVersion <= this.current.InventoryProjectionVersion)
            {
                return Task.FromResult(false);
            }

            this.current = this.current with
            {
                AvailableStock = availableStock,
                ReservedStock = reservedStock,
                InventoryProjectionVersion = inventoryVersion
            };
            return Task.FromResult(true);
        }

        public Task<bool> ApplyOrderCompletedAsync(ProductId productId, int soldDelta, DateTimeOffset soldAtUtc,
            long orderEventVersion, CancellationToken cancellationToken = default)
        {
            if (orderEventVersion <= this.current.OrderProjectionVersion)
            {
                return Task.FromResult(false);
            }

            this.current = this.current with
            {
                TotalSoldCount = this.current.TotalSoldCount + soldDelta,
                LastSoldAtUtc = soldAtUtc,
                OrderProjectionVersion = orderEventVersion
            };
            return Task.FromResult(true);
        }
    }

    private sealed class StubCatalogUnitOfWorkFactory(Product? product = null, ProductImage? initialImage = null)
        : ICatalogUnitOfWorkFactory
    {
        private readonly StubProductRepository repository = new(product, initialImage);

        internal int BeginCalls
        {
            get;
            private set;
        }

        internal ProductImage? StoredImage => this.repository.StoredImage;

        public Task<ICatalogUnitOfWork> BeginAsync(
            Guid? actorUserId = null,
            string? traceContext = null,
            CancellationToken cancellationToken = default)
        {
            BeginCalls++;
            return Task.FromResult<ICatalogUnitOfWork>(new StubCatalogUnitOfWork(this.repository,
                new StubOwnerReadModel(product?.OwnerId.Value)));
        }

        private sealed class StubCatalogUnitOfWork(IProductRepository products, IOwnerReadModel owners)
            : ICatalogUnitOfWork
        {
            public IProductRepository Products => products;
            public IOwnerReadModel Owners => owners;
            public IProductAuditReader Audit => throw new NotImplementedException();
            public IProcessedIdentityEventRepository IdentityEvents => throw new NotImplementedException();

            public Task AppendOutboxAsync(ProductsFlow.Kernel.Domain.Abstractions.IDomainEvent message,
                CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public Task CommitAsync(CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public Task RollbackAsync(CancellationToken cancellationToken = default)
            {
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync()
            {
                return ValueTask.CompletedTask;
            }
        }

        private sealed class StubOwnerReadModel(Guid? ownerId) : IOwnerReadModel
        {
            public Task<OwnerSnapshot?> GetAsync(Guid userId, CancellationToken cancellationToken = default) =>
                Task.FromResult(userId == ownerId ? new OwnerSnapshot(userId, "user", true, 0) : null);

            public Task<OwnerSnapshot?> LockForWriteAsync(Guid userId, CancellationToken cancellationToken = default) =>
                GetAsync(userId, cancellationToken);

            public Task<bool> ApplyAsync(Guid userId, string? role, bool? isActive, long outboxId,
                CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }

        private sealed class StubProductRepository(Product? storedProduct, ProductImage? storedImage)
            : IProductRepository
        {
            private ProductImage? currentImage = storedImage;
            internal ProductImage? StoredImage => this.currentImage;

            public Task<Product?> GetByIdAsync(ProductId productId, bool forUpdate = false,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult(
                    storedProduct is not null && storedProduct.Id == productId ? storedProduct : null);
            }

            public Task<UnitResult<DomainError>> AddAsync(Product product,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult(UnitResult.Success<DomainError>());
            }

            public Task<UnitResult<DomainError>> SaveAsync(Product product,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult(UnitResult.Success<DomainError>());
            }

            public Task<ProductImage?> GetProductImageAsync(ProductId productId,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult(this.currentImage is not null && this.currentImage.ProductId == productId
                    ? this.currentImage
                    : null);
            }

            public Task<IReadOnlyDictionary<ProductId, ProductImage>> GetProductImagesByIdsAsync(
                IReadOnlyList<ProductId> productIds,
                CancellationToken cancellationToken = default)
            {
                var map = new Dictionary<ProductId, ProductImage>();
                if (this.currentImage is not null)
                {
                    map[this.currentImage.ProductId] = this.currentImage;
                }

                return Task.FromResult<IReadOnlyDictionary<ProductId, ProductImage>>(map);
            }

            public Task<ProductImage> UpsertProductImageAsync(ProductImage image, OwnerId actorUserId,
                CancellationToken cancellationToken = default)
            {
                this.currentImage = image;
                return Task.FromResult(image);
            }

            public Task DeleteProductImageAsync(ProductId productId, OwnerId actorUserId,
                CancellationToken cancellationToken = default)
            {
                this.currentImage = null;
                return Task.CompletedTask;
            }

            public Task<ProductPage> ListAsync(
                int limit,
                CatalogListCursor? after = null,
                CatalogListCursor? before = null,
                string? category = null,
                decimal? minPrice = null,
                decimal? maxPrice = null,
                ProductListSortOption sort = ProductListSortOption.Newest,
                CancellationToken cancellationToken = default)
            {
                return Task.FromResult(new ProductPage([], new PageInfo(null, null, false, false)));
            }
        }
    }

    private sealed class BatchQuoteUnitOfWorkFactory(
        IReadOnlyList<ProductState> products,
        IReadOnlyList<OwnerSnapshot> owners) : ICatalogUnitOfWorkFactory
    {
        public int BeginCalls { get; private set; }
        public int ProductBatchCalls { get; private set; }
        public int ProductSingleCalls { get; private set; }
        public int OwnerBatchCalls { get; private set; }
        public int OwnerSingleCalls { get; private set; }

        public Task<ICatalogUnitOfWork> BeginAsync(
            Guid? actorUserId = null,
            string? traceContext = null,
            CancellationToken cancellationToken = default)
        {
            BeginCalls++;
            return Task.FromResult<ICatalogUnitOfWork>(new Unit(this, products, owners));
        }

        private sealed class Unit(
            BatchQuoteUnitOfWorkFactory parent,
            IReadOnlyList<ProductState> products,
            IReadOnlyList<OwnerSnapshot> owners) : ICatalogUnitOfWork
        {
            public IProductRepository Products { get; } = new ProductRepo(parent, products);
            public IProductAuditReader Audit => throw new NotSupportedException();
            public IOwnerReadModel Owners { get; } = new OwnerRepo(parent, owners);
            public IProcessedIdentityEventRepository IdentityEvents => throw new NotSupportedException();
            public Task AppendOutboxAsync(ProductsFlow.Kernel.Domain.Abstractions.IDomainEvent message, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class ProductRepo(BatchQuoteUnitOfWorkFactory parent, IReadOnlyList<ProductState> products) : IProductRepository
        {
            public Task<ProductState?> GetSnapshotAsync(ProductId productId, CancellationToken cancellationToken = default)
            {
                parent.ProductSingleCalls++;
                return Task.FromResult(products.FirstOrDefault(p => p.Id == productId));
            }

            public Task<IReadOnlyDictionary<Guid, ProductState>> GetSnapshotsBatchAsync(
                IReadOnlyCollection<ProductId> productIds, CancellationToken cancellationToken = default)
            {
                parent.ProductBatchCalls++;
                var set = productIds.Select(id => id.Value).ToHashSet();
                IReadOnlyDictionary<Guid, ProductState> map = products.Where(p => set.Contains(p.Id.Value)).ToDictionary(p => p.Id.Value);
                return Task.FromResult(map);
            }

            public Task<Product?> GetByIdAsync(ProductId productId, bool forUpdate = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<UnitResult<DomainError>> AddAsync(Product product, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<UnitResult<DomainError>> SaveAsync(Product product, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<ProductImage?> GetProductImageAsync(ProductId productId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<IReadOnlyDictionary<ProductId, ProductImage>> GetProductImagesByIdsAsync(IReadOnlyList<ProductId> productIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<ProductImage> UpsertProductImageAsync(ProductImage image, OwnerId actorUserId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task DeleteProductImageAsync(ProductId productId, OwnerId actorUserId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<ProductPage> ListAsync(int limit, CatalogListCursor? after = null, CatalogListCursor? before = null, string? category = null, decimal? minPrice = null, decimal? maxPrice = null, ProductListSortOption sort = ProductListSortOption.Newest, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }

        private sealed class OwnerRepo(BatchQuoteUnitOfWorkFactory parent, IReadOnlyList<OwnerSnapshot> owners) : IOwnerReadModel
        {
            public Task<OwnerSnapshot?> GetAsync(Guid userId, CancellationToken cancellationToken = default)
            {
                parent.OwnerSingleCalls++;
                return Task.FromResult(owners.FirstOrDefault(o => o.UserId == userId));
            }

            public Task<IReadOnlyDictionary<Guid, OwnerSnapshot>> GetBatchAsync(
                IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
            {
                parent.OwnerBatchCalls++;
                var set = userIds.ToHashSet();
                IReadOnlyDictionary<Guid, OwnerSnapshot> map = owners.Where(o => set.Contains(o.UserId)).ToDictionary(o => o.UserId);
                return Task.FromResult(map);
            }

            public Task<OwnerSnapshot?> LockForWriteAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task<bool> ApplyAsync(Guid userId, string? role, bool? isActive, long outboxId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }
    }
}
