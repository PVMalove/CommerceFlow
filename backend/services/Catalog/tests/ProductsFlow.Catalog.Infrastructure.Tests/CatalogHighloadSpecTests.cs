using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Application.Search;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Catalog.ReadModel.Postgres;
using ProductsFlow.Catalog.ReadModel.Postgres.Caching;
using ProductsFlow.Catalog.ReadModel.Postgres.Routing;
using ProductsFlow.Catalog.Search;
using ProductsFlow.Kernel.Domain.Pagination;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Комплексные тесты реализации <c>docs/architecture/catalog-highload-spec.md</c>:
/// 1) частичная фиксация пакетов Outbox при прерывании;
/// 2) межрепличная защита от Cache Stampede (fencing-токен Redis, 3 реплики, отмена вызывающего, бюджет конкурентности и <c>503</c>);
/// 3) кэширование публичных карточек и 1-й страницы PostgreSQL Read-Model;
/// 4) свежесть read-реплик с ограниченной квотой fallback на primary;
/// 5) версионированное шардирование <c>tenant_id → shard_id</c> без cross-shard fan-out.
/// </summary>
public sealed class CatalogHighloadSpecTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// §2 Outbox: при обрыве публикации в середине пакета фиксируются только уже обработанные сообщения,
    /// а неподтверждённый хвост не помечается опубликованным.
    /// </summary>
    [Fact]
    public async Task OutboxPublisherFlushesOnlyCompletedPrefixOnMidBatchFailure()
    {
        var claimed = Enumerable.Range(1, 5)
            .Select(i => new OutboxMessage(
                Id: i,
                AggregateType: "Product",
                AggregateId: Guid.NewGuid(),
                EventType: "product.updated.v2",
                Payload: new Dictionary<string, object?>(),
                OccurredAt: BaseUtc.AddSeconds(-1),
                PublishedAt: null,
                Attempts: 0,
                NextAttemptAt: null,
                TraceContext: null))
            .ToArray();

        var leasedOutbox = new RecordingLeasedOutbox(claimed);
        var transport = new FailAtIndexOutboxTransport(failAtOneBasedIndex: 3);
        using var metrics = new OutboxMetrics();
        var publisher = new OutboxPublisher(
            leasedOutbox,
            transport,
            new FixedClock(BaseUtc),
            batchSize: 5,
            publishTimeout: TimeSpan.FromSeconds(5),
            leaseDuration: TimeSpan.FromSeconds(45),
            metrics: metrics);

        await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.RunBatchAsync());

        Assert.Single(leasedOutbox.CompletedBatches);
        var flushed = leasedOutbox.CompletedBatches[0];
        Assert.Equal(2, flushed.Count);
        Assert.All(flushed, msg => Assert.NotNull(msg.PublishedAt));
        Assert.Equal([1L, 2L], flushed.Select(m => m.Id).ToArray());
    }

    /// <summary>
    /// §4 Cache Stampede (3 реплики): одновременный промах по одному горячему ключу на 3 независимых репликах
    /// приводит ровно к 1 чтению OpenSearch благодаря межрепличной аренде с fencing-токеном в Redis.
    /// </summary>
    [Fact]
    public async Task SearchDistributedLeaseCoalescesAcrossThreeReplicasToSingleSourceLoad()
    {
        var sharedRedis = new InMemoryFencedSearchCacheStore();
        var openSearchCalls = 0;
        var startedGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new StaticOptionsMonitor<CatalogSearchOptions>(new CatalogSearchOptions
        {
            OpenSearchAddress = new Uri("http://opensearch:9200"),
            EnableDistributedLease = true,
            LeaseDurationMs = 5000,
            FollowerWaitDeadlineMs = 2000,
            FollowerPollIntervalMs = 15,
            FirstPageCacheTtlSeconds = 25,
            CacheTtlJitterSeconds = 3,
            MaxVisibilityBudgetSeconds = 30,
        });

        var samplePage = CreateSampleSearchPage();
        var inner = new DelegateSearchReader(async (_, ct) =>
        {
            Interlocked.Increment(ref openSearchCalls);
            startedGate.TrySetResult();
            await releaseGate.Task.WaitAsync(ct);
            return samplePage;
        });

        using var metrics = new CatalogSearchMetrics();
        // 3 независимых экземпляра декоратора и локального координатора имитируют 3 разных пода Catalog API.
        using var sf1 = new SearchSingleFlightCoordinator();
        using var sf2 = new SearchSingleFlightCoordinator();
        using var sf3 = new SearchSingleFlightCoordinator();
        var replica1 = new CachedProductSearchReader(inner, sharedRedis, sf1, options, metrics, NullLogger<CachedProductSearchReader>.Instance);
        var replica2 = new CachedProductSearchReader(inner, sharedRedis, sf2, options, metrics, NullLogger<CachedProductSearchReader>.Instance);
        var replica3 = new CachedProductSearchReader(inner, sharedRedis, sf3, options, metrics, NullLogger<CachedProductSearchReader>.Instance);

        var criteria = new ProductSearchCriteria("кофе", null, null, null, SearchSortOption.Relevance, 20, null)
        {
            TenantId = Guid.NewGuid()
        };

        var t1 = replica1.SearchAsync(criteria);
        await startedGate.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var t2 = replica2.SearchAsync(criteria);
        var t3 = replica3.SearchAsync(criteria);

        releaseGate.SetResult();
        var results = await Task.WhenAll(t1, t2, t3);

        Assert.Equal(1, openSearchCalls);
        Assert.All(results, page => Assert.Single(page.Items));
    }

    /// <summary>
    /// §4 Fencing token: запоздавший владелец истёкшей аренды не может перезаписать более новую запись кэша
    /// и не может удалить аренду нового владельца.
    /// </summary>
    [Fact]
    public async Task StaleLeaseTokenCannotOverwriteFreshCacheValueOrReleaseNewLease()
    {
        var store = new InMemoryFencedSearchCacheStore();
        const string lockKey = "catalog:search:k1:lock";
        const string cacheKey = "catalog:search:k1";

        Assert.True(await store.TryAcquireLeaseAsync(lockKey, "token-old", TimeSpan.FromMilliseconds(50)));
        store.ForceExpireLease(lockKey);

        Assert.True(await store.TryAcquireLeaseAsync(lockKey, "token-new", TimeSpan.FromSeconds(5)));
        Assert.True(await store.TrySetWithLeaseAsync(lockKey, "token-new", cacheKey, "{\"v\":\"fresh\"}", TimeSpan.FromSeconds(30)));

        // Запоздавший владелец с устаревшим token-old получает отказ записи и не сносит чужую аренду.
        Assert.False(await store.TrySetWithLeaseAsync(lockKey, "token-old", cacheKey, "{\"v\":\"stale\"}", TimeSpan.FromSeconds(30)));
        await store.ReleaseLeaseAsync(lockKey, "token-old");

        Assert.Equal("{\"v\":\"fresh\"}", await store.GetStringAsync(cacheKey));
        Assert.Equal("token-new", store.GetActiveLeaseToken(lockKey));
    }

    /// <summary>
    /// §4 Отмена одного вызывающего запроса снимает только его ожидание и не отменяет загрузку лидера;
    /// при отказе Redis с исчерпанием бюджета конкурентности возвращается <see cref="CatalogCapacityExceededException"/> (503).
    /// </summary>
    [Fact]
    public async Task CallerCancellationDoesNotCancelLeaderAndRedisFailureEnforcesConcurrencyBudget503()
    {
        var samplePage = CreateSampleSearchPage();
        var leaderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var leaderRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var inner = new DelegateSearchReader(async (_, ct) =>
        {
            leaderStarted.TrySetResult();
            await leaderRelease.Task.WaitAsync(ct);
            return samplePage;
        });

        var options = new StaticOptionsMonitor<CatalogSearchOptions>(new CatalogSearchOptions
        {
            OpenSearchAddress = new Uri("http://opensearch:9200"),
            MaxConcurrentOpenSearchLoads = 1,
            ConcurrencyWaitTimeoutMs = 50,
        });

        using var metrics = new CatalogSearchMetrics();
        using var singleFlight = new SearchSingleFlightCoordinator(maxConcurrentLoads: 1);
        var failingRedis = new FailingSearchCacheStore();
        var reader = new CachedProductSearchReader(inner, failingRedis, singleFlight, options, metrics, NullLogger<CachedProductSearchReader>.Instance);

        var criteria = new ProductSearchCriteria("tea", null, null, null, SearchSortOption.Relevance, 20, null)
        {
            TenantId = Guid.NewGuid()
        };

        // 1. Занимаем единственный слот бюджета конкурентности.
        var first = reader.SearchAsync(criteria);
        await leaderStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // 2. Второй запрос при отказе Redis и занятом бюджете получает управляемый 503 (CatalogCapacityExceededException).
        await Assert.ThrowsAsync<CatalogCapacityExceededException>(() => reader.SearchAsync(criteria));

        // 3. Проверяем изоляцию отмены: на живом Single-Flight отмена второго клиента не роняет лидера.
        using var sfLive = new SearchSingleFlightCoordinator(maxConcurrentLoads: 4);
        var liveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var liveCalls = 0;
        var liveTask1 = sfLive.RunAsync("k", async () =>
        {
            Interlocked.Increment(ref liveCalls);
            await liveGate.Task;
            return samplePage;
        }, CancellationToken.None);

        using var cts = new CancellationTokenSource();
        var liveTask2 = sfLive.RunAsync("k", () => Task.FromResult(samplePage), cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => liveTask2);
        liveGate.SetResult();
        var completed = await liveTask1;
        Assert.Equal(1, liveCalls);
        Assert.Single(completed.Items);

        leaderRelease.SetResult();
        _ = await first;
    }

    /// <summary>
    /// §4 Ограничение TTL джиттером внутри бюджета видимости и запаса подписанных URL.
    /// </summary>
    [Fact]
    public void CacheEffectiveTtlRespectsVisibilityBudgetAndSignedUrlMargin()
    {
        var searchOptions = new CatalogSearchOptions
        {
            OpenSearchAddress = new Uri("http://opensearch:9200"),
            FirstPageCacheTtlSeconds = 120,
            MaxVisibilityBudgetSeconds = 30,
            SignedUrlTtlSeconds = 40, // cap = 40 - 20 = 20s
            CacheTtlJitterSeconds = 5,
        };

        for (var i = 0; i < 20; i++)
        {
            var ttl = searchOptions.ComputeEffectiveTtl();
            Assert.InRange(ttl.TotalSeconds, 15.0, 20.0);
        }
    }

    /// <summary>
    /// §4 Кэширование PostgreSQL Read-Model: кэшируются ТОЛЬКО публичные активные карточки и 1-я страница списка,
    /// неактивные карточки и курсорная пагинация не попадают в кэш.
    /// </summary>
    [Fact]
    public async Task ReadModelCacheCachesOnlyPublicActiveCardsAndFirstPage()
    {
        var tenantId = Guid.NewGuid();
        var activeCard = CreateCard(Guid.NewGuid(), ProductStatus.Active, ownerIsActive: true);
        var inactiveCard = CreateCard(Guid.NewGuid(), ProductStatus.Inactive, ownerIsActive: true);

        var dbCardCalls = 0;
        var dbListCalls = 0;
        var inner = new StubCardReader(
            getById: (_, id) =>
            {
                Interlocked.Increment(ref dbCardCalls);
                return id.Value == activeCard.ProductId ? activeCard : inactiveCard;
            },
            list: _ =>
            {
                Interlocked.Increment(ref dbListCalls);
                return new Page<CatalogProductCardRecord>([activeCard], new PageInfo("next-cursor", null, true, false));
            });

        var options = new StaticOptionsMonitor<CatalogReadModelCacheOptions>(new CatalogReadModelCacheOptions
        {
            Enabled = true,
            CardTtlSeconds = 20,
            FirstPageListTtlSeconds = 15,
            TtlJitterSeconds = 2,
            MaxVisibilityBudgetSeconds = 30,
        });

        using var metrics = new CatalogReadModelMetrics();
        using var singleFlight = new ReadModelSingleFlightCoordinator(maxConcurrentLoads: 8);
        var store = new InMemoryFencedReadModelCacheStore();
        var reader = new CachedCatalogProductCardReader(inner, store, singleFlight, options, metrics, NullLogger<CachedCatalogProductCardReader>.Instance);

        // Активная карточка: 2 запроса → 1 обращение к PostgreSQL.
        _ = await reader.GetByIdInTenantAsync(tenantId, ProductId.Create(activeCard.ProductId).Value, CancellationToken.None);
        _ = await reader.GetByIdInTenantAsync(tenantId, ProductId.Create(activeCard.ProductId).Value, CancellationToken.None);
        Assert.Equal(1, dbCardCalls);

        // Неактивная карточка НЕ кэшируется: 2 запроса → 2 обращения к PostgreSQL.
        _ = await reader.GetByIdInTenantAsync(tenantId, ProductId.Create(inactiveCard.ProductId).Value, CancellationToken.None);
        _ = await reader.GetByIdInTenantAsync(tenantId, ProductId.Create(inactiveCard.ProductId).Value, CancellationToken.None);
        Assert.Equal(3, dbCardCalls);

        // Первая страница списка кэшируется; вторая страница (с курсором) всегда идёт мимо кэша.
        var page1 = new ProductCardListCriteria(20, "electronics", null, null, true, CatalogProductCardSortOption.Popular, null)
        {
            TenantId = tenantId
        };
        var page2 = page1 with { AfterCursor = "cursor-2" };

        _ = await reader.ListAsync(page1);
        _ = await reader.ListAsync(page1);
        Assert.Equal(1, dbListCalls);

        _ = await reader.ListAsync(page2);
        Assert.Equal(2, dbListCalls);
    }

    /// <summary>
    /// §5.1 Read Replica Freshness Gate + ограниченная квота fallback на primary:
    /// свежая реплика обслуживает чтение, отставшая/недоступная переключается на primary в рамках квоты (при переполнении — 503).
    /// </summary>
    [Fact]
    public async Task ReadReplicaFreshnessGateRoutesFreshReplicaAndBoundsPrimaryFallbackQuota()
    {
        var options = new StaticOptionsMonitor<CatalogReadModelPostgresOptions>(new CatalogReadModelPostgresOptions
        {
            ConnectionString = "Host=primary.local;Port=5432;Database=catalog_read;Username=u;Password=p",
            ReadReplicaConnectionString = "Host=replica.local;Port=5432;Database=catalog_read;Username=u;Password=p",
            MaxReplicaLagSeconds = 5.0,
            MaxPrimaryFallbackConcurrency = 1,
            PrimaryFallbackWaitTimeoutMs = 40,
        });

        using var metrics = new CatalogReadModelMetrics();
        using var router = new CatalogReadModelShardRouter(options, metrics, NullLogger<CatalogReadModelShardRouter>.Instance);

        Assert.True(router.HasAnyReadReplicas);

        // Свежая реплика (lag 0.5s <= 5.0s) -> чтение с replica.
        router.UpdateReplicaFreshness("default", isHealthy: true, lagSeconds: 0.5);
        var freshRoute = router.ResolveReadEndpoint(Guid.NewGuid());
        Assert.Equal("replica", freshRoute.Target);
        Assert.False(freshRoute.IsFallbackToPrimary);

        // Отставшая реплика (lag 12.0s > 5.0s) -> fallback на primary.
        router.UpdateReplicaFreshness("default", isHealthy: true, lagSeconds: 12.0);
        var staleRoute = router.ResolveReadEndpoint(Guid.NewGuid());
        Assert.Equal("fallback", staleRoute.Target);
        Assert.True(staleRoute.IsFallbackToPrimary);

        // Переполнение квоты fallback (MaxPrimaryFallbackConcurrency = 1) -> управляемый 503.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var firstFallback = router.ExecuteReadAsync(staleRoute, async (_, ct) =>
        {
            entered.SetResult();
            await gate.Task.WaitAsync(ct);
            return 1;
        }, CancellationToken.None);

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<CatalogCapacityExceededException>(() =>
            router.ExecuteReadAsync(staleRoute, (_, _) => Task.FromResult(2), CancellationToken.None));

        gate.SetResult();
        Assert.Equal(1, await firstFallback);
    }

    /// <summary>
    /// §5.2 Версионированный реестр шардирования <c>tenant_id → shard_id</c>:
    /// детерминированная маршрутизация на 2 шарда + выделенный legacy-шард, управляемая ошибка для неизвестного tenant
    /// (без cross-shard fan-out) и полный список primary-шардов для доставки глобальных событий Identity.
    /// </summary>
    [Fact]
    public void VersionedShardRouterRoutesTenantsAndLegacyAndRejectsUnknownTenantWithoutFanOut()
    {
        var tenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var largeTenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var unknownTenant = Guid.Parse("99999999-9999-9999-9999-999999999999");

        var options = new StaticOptionsMonitor<CatalogReadModelPostgresOptions>(new CatalogReadModelPostgresOptions
        {
            ConnectionString = "Host=legacy.local;Port=5432;Database=catalog_read;Username=u;Password=p",
            Sharding = new CatalogReadModelShardingOptions
            {
                Enabled = true,
                RegistryVersion = 3,
                LegacyShardId = "legacy",
                Shards = new Dictionary<string, CatalogReadModelShardEndpointOptions>(StringComparer.Ordinal)
                {
                    ["shard-1"] = new()
                    {
                        PrimaryConnectionString = "Host=shard1-primary.local;Port=5432;Database=catalog_read;Username=u;Password=p",
                        ReadReplicaConnectionString = "Host=shard1-replica.local;Port=5432;Database=catalog_read;Username=u;Password=p",
                    },
                    ["shard-2"] = new()
                    {
                        PrimaryConnectionString = "Host=shard2-primary.local;Port=5432;Database=catalog_read;Username=u;Password=p",
                    },
                    ["legacy"] = new()
                    {
                        PrimaryConnectionString = "Host=legacy-primary.local;Port=5432;Database=catalog_read;Username=u;Password=p",
                    },
                },
                TenantAssignments = new Dictionary<Guid, string>
                {
                    [tenantA] = "shard-1",
                    [largeTenantB] = "shard-2",
                },
            },
        });

        using var metrics = new CatalogReadModelMetrics();
        using var router = new CatalogReadModelShardRouter(options, metrics, NullLogger<CatalogReadModelShardRouter>.Instance);

        Assert.Equal(3, router.RegistryVersion);
        Assert.Equal("shard-1", router.ResolveReadEndpoint(tenantA).ShardId);
        Assert.Equal("replica", router.ResolveReadEndpoint(tenantA).Target);
        Assert.Equal("shard-2", router.ResolveReadEndpoint(largeTenantB).ShardId);
        Assert.Equal("primary", router.ResolveReadEndpoint(largeTenantB).Target);
        Assert.Equal("legacy", router.ResolveWriteEndpoint(null).ShardId);

        // Неизвестный tenant завершается управляемой ошибкой без поиска по всем шардам.
        var ex = Assert.Throws<CatalogShardNotAssignedException>(() => router.ResolveReadEndpoint(unknownTenant));
        Assert.Equal(unknownTenant, ex.TenantId);
        Assert.Equal(3, ex.RegistryVersion);

        // Глобальные события Identity доставляются на все 3 активных шарда.
        var allPrimaries = router.GetAllPrimaryShards();
        Assert.Equal(3, allPrimaries.Count);
        Assert.Contains(allPrimaries, s => s.ShardId == "shard-1");
        Assert.Contains(allPrimaries, s => s.ShardId == "shard-2");
        Assert.Contains(allPrimaries, s => s.ShardId == "legacy");
    }

    private static Page<ProductView> CreateSampleSearchPage() =>
        new(
            [new ProductView(Guid.NewGuid(), "Espresso", "Arabica", 19.90m, "coffee", Guid.NewGuid(), true)],
            new PageInfo(null, null, false, false));

    private static CatalogProductCardRecord CreateCard(Guid id, ProductStatus status, bool ownerIsActive) =>
        new(
            ProductId: id,
            Name: "Item",
            Description: "Desc",
            Price: 49.99m,
            Category: "electronics",
            Status: status,
            CreatedAtUtc: BaseUtc,
            ImageS3Key: null,
            ImageUpdatedAtUtc: null,
            OwnerId: Guid.NewGuid(),
            OwnerRole: "seller",
            OwnerIsActive: ownerIsActive,
            AvailableStock: 10,
            ReservedStock: 0,
            TotalSoldCount: 5,
            LastSoldAtUtc: BaseUtc,
            CatalogSearchRevision: 1,
            OwnerProjectionVersion: 1,
            InventoryProjectionVersion: 1,
            OrderProjectionVersion: 1);

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class StaticOptionsMonitor<T>(T currentValue) : IOptionsMonitor<T>
    {
        public T CurrentValue => currentValue;
        public T Get(string? name) => currentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class RecordingLeasedOutbox(IReadOnlyList<OutboxMessage> claimed) : IOutboxTransactionFactory, ILeasedOutbox
    {
        public List<IReadOnlyList<OutboxMessage>> CompletedBatches { get; } = [];

        public Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException("Leased path should be used.");

        public Task<IReadOnlyList<OutboxMessage>> ClaimAsync(
            int limit, DateTimeOffset now, Guid leaseId, DateTimeOffset leaseUntil, CancellationToken cancellationToken) =>
            Task.FromResult(claimed);

        public Task CompleteAsync(Guid leaseId, IReadOnlyList<OutboxMessage> messages, CancellationToken cancellationToken)
        {
            this.CompletedBatches.Add(messages.ToArray());
            return Task.CompletedTask;
        }
    }

    private sealed class FailAtIndexOutboxTransport(int failAtOneBasedIndex) : IOutboxTransport
    {
        private int count;

        public Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref this.count) == failAtOneBasedIndex)
            {
                throw new InvalidOperationException("Simulated broker channel disconnect.");
            }

            return Task.FromResult(true);
        }
    }

    private sealed class DelegateSearchReader(
        Func<ProductSearchCriteria, CancellationToken, Task<Page<ProductView>>> handler) : IProductSearchReader
    {
        public Task<Page<ProductView>> SearchAsync(ProductSearchCriteria criteria, CancellationToken cancellationToken = default) =>
            handler(criteria, cancellationToken);
    }

    private sealed class InMemoryFencedSearchCacheStore : ISearchCacheStore
    {
        private readonly ConcurrentDictionary<string, string> values = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, string> leases = new(StringComparer.Ordinal);
        private readonly Lock sync = new();

        public Task<string?> GetStringAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(this.values.TryGetValue(key, out var val) ? val : null);

        public Task SetStringAsync(string key, string payload, TimeSpan ttl, CancellationToken cancellationToken = default)
        {
            this.values[key] = payload;
            return Task.CompletedTask;
        }

        public Task<bool> TryAcquireLeaseAsync(string lockKey, string token, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
        {
            lock (this.sync)
            {
                return Task.FromResult(this.leases.TryAdd(lockKey, token));
            }
        }

        public Task<bool> TrySetWithLeaseAsync(
            string lockKey, string token, string cacheKey, string payload, TimeSpan cacheTtl, CancellationToken cancellationToken = default)
        {
            lock (this.sync)
            {
                if (!this.leases.TryGetValue(lockKey, out var current) || !string.Equals(current, token, StringComparison.Ordinal))
                {
                    return Task.FromResult(false);
                }

                this.values[cacheKey] = payload;
                return Task.FromResult(true);
            }
        }

        public Task ReleaseLeaseAsync(string lockKey, string token, CancellationToken cancellationToken = default)
        {
            lock (this.sync)
            {
                if (this.leases.TryGetValue(lockKey, out var current) && string.Equals(current, token, StringComparison.Ordinal))
                {
                    this.leases.TryRemove(lockKey, out _);
                }
            }

            return Task.CompletedTask;
        }

        public void ForceExpireLease(string lockKey)
        {
            lock (this.sync)
            {
                this.leases.TryRemove(lockKey, out _);
            }
        }

        public string? GetActiveLeaseToken(string lockKey) =>
            this.leases.TryGetValue(lockKey, out var current) ? current : null;
    }

    private sealed class FailingSearchCacheStore : ISearchCacheStore
    {
        public Task<string?> GetStringAsync(string key, CancellationToken cancellationToken = default) =>
            throw new TimeoutException("Redis unavailable.");

        public Task SetStringAsync(string key, string payload, TimeSpan ttl, CancellationToken cancellationToken = default) =>
            throw new TimeoutException("Redis unavailable.");

        public Task<bool> TryAcquireLeaseAsync(string lockKey, string token, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
            throw new TimeoutException("Redis unavailable.");
    }

    private sealed class InMemoryFencedReadModelCacheStore : IReadModelCacheStore
    {
        private readonly InMemoryFencedSearchCacheStore inner = new();

        public Task<string?> GetStringAsync(string key, CancellationToken cancellationToken = default) =>
            this.inner.GetStringAsync(key, cancellationToken);

        public Task<bool> TryAcquireLeaseAsync(string lockKey, string token, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
            this.inner.TryAcquireLeaseAsync(lockKey, token, leaseDuration, cancellationToken);

        public Task<bool> TrySetWithLeaseAsync(string lockKey, string token, string cacheKey, string payload, TimeSpan cacheTtl, CancellationToken cancellationToken = default) =>
            this.inner.TrySetWithLeaseAsync(lockKey, token, cacheKey, payload, cacheTtl, cancellationToken);

        public Task ReleaseLeaseAsync(string lockKey, string token, CancellationToken cancellationToken = default) =>
            this.inner.ReleaseLeaseAsync(lockKey, token, cancellationToken);
    }

    private sealed class StubCardReader(
        Func<Guid?, ProductId, CatalogProductCardRecord?> getById,
        Func<ProductCardListCriteria, Page<CatalogProductCardRecord>> list) : ICatalogProductCardReader
    {
        public Task<CatalogProductCardRecord?> GetByIdAsync(ProductId productId, CancellationToken cancellationToken = default) =>
            Task.FromResult(getById(null, productId));

        public Task<CatalogProductCardRecord?> GetByIdInTenantAsync(Guid tenantId, ProductId productId, CancellationToken cancellationToken) =>
            Task.FromResult(getById(tenantId, productId));

        public Task<Page<CatalogProductCardRecord>> ListAsync(ProductCardListCriteria criteria, CancellationToken cancellationToken = default) =>
            Task.FromResult(list(criteria));
    }
}
