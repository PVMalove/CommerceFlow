using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using ProductsFlow.Inventory.ReadModel.MongoDb.Documents;

namespace ProductsFlow.Inventory.ReadModel.MongoDb;

/// <summary>
/// Контракт идемпотентной инициализации индексов коллекций MongoDB Read-Model (для <c>Host.Migrator</c>).
/// </summary>
public interface IInventoryReadModelSchemaInitializer
{
    /// <summary>
    /// Создаёт рабочие индексы коллекций <c>inventory_stock_views</c> и <c>inventory_reservation_views</c>.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task EnsureIndexesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Проверка доступности кластера MongoDB Read-Model для readiness-зонда.
/// </summary>
public interface IInventoryMongoReadinessProbe
{
    /// <summary>
    /// Выполняет команду <c>{ ping: 1 }</c> в MongoDB Read-Model БД.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены проверки.</param>
    /// <returns><c>true</c>, если MongoDB отвечает; иначе <c>false</c>.</returns>
    Task<bool> CheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Продакшен-хранилище документных проекций Inventory на базе <c>MongoDB.Driver 3.14.1</c>.
/// Использует ленивый <see cref="IMongoClient"/> (безопасен при <c>ValidateOnBuild = true</c>)
/// и атомарный watermark-upsert (<c>projection_version &lt; incoming</c>) для идемпотентности при <c>at-least-once</c> из Kafka.
/// </summary>
public sealed class MongoInventoryReadModelStore
    : IInventoryReadModelStore, IInventoryReadModelSchemaInitializer, IInventoryMongoReadinessProbe, IDisposable
{
    private const int DuplicateKeyErrorCode = 11000;

    private readonly IOptionsMonitor<InventoryMongoOptions> optionsMonitor;
    private readonly InventoryMongoMetrics metrics;
    private readonly ILogger<MongoInventoryReadModelStore> logger;
    private readonly Lazy<IMongoClient> clientLazy;
    private readonly bool ownsClient;

    /// <summary>
    /// Инициализирует ленивое подключение к MongoDB Read-Model БД.
    /// </summary>
    /// <param name="optionsMonitor">Монитор параметров подключения и имён коллекций MongoDB.</param>
    /// <param name="metrics">Синглтон метрик MongoDB.</param>
    /// <param name="logger">Структурированный журнал адаптера.</param>
    public MongoInventoryReadModelStore(
        IOptionsMonitor<InventoryMongoOptions> optionsMonitor,
        InventoryMongoMetrics metrics,
        ILogger<MongoInventoryReadModelStore> logger)
    {
        this.optionsMonitor = optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor));
        this.metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ownsClient = true;
        clientLazy = new Lazy<IMongoClient>(CreateMongoClient, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Внутренний конструктор для детерминированного модульного тестирования с подменным <see cref="IMongoClient"/>.
    /// </summary>
    internal MongoInventoryReadModelStore(
        IMongoClient client,
        IOptionsMonitor<InventoryMongoOptions> optionsMonitor,
        InventoryMongoMetrics metrics,
        ILogger<MongoInventoryReadModelStore> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        this.optionsMonitor = optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor));
        this.metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ownsClient = false;
        clientLazy = new Lazy<IMongoClient>(() => client, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <inheritdoc />
    public async Task<InventoryStockDocument?> GetStockByProductIdAsync(
        Guid productId,
        CancellationToken cancellationToken = default)
    {
        var collection = GetStockCollection();
        var key = productId.ToString("D");
        var filter = Builders<MongoInventoryStockDocument>.Filter.Eq(x => x.ProductId, key);

        var doc = await collection.Find(filter).FirstOrDefaultAsync(cancellationToken);
        metrics.RecordOperation("stock", "get", "success");
        return doc?.ToDocument();
    }

    /// <inheritdoc />
    public async Task<InventoryReservationDocument?> GetReservationByOrderIdAsync(
        Guid orderId,
        CancellationToken cancellationToken = default)
    {
        var collection = GetReservationCollection();
        var key = orderId.ToString("D");
        var filter = Builders<MongoInventoryReservationDocument>.Filter.Eq(x => x.OrderId, key);

        var doc = await collection.Find(filter).FirstOrDefaultAsync(cancellationToken);
        metrics.RecordOperation("reservation", "get", "success");
        return doc?.ToDocument();
    }

    /// <inheritdoc />
    public async Task UpsertStockAsync(InventoryStockDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        var bson = MongoInventoryStockDocument.From(document);
        var collection = GetStockCollection();
        await UpsertMonotonicAsync(
            collection,
            collectionLabel: "stock",
            key: bson.ProductId,
            incomingVersion: bson.ProjectionVersion,
            idFilter: Builders<MongoInventoryStockDocument>.Filter.Eq(x => x.ProductId, bson.ProductId),
            versionFilter: Builders<MongoInventoryStockDocument>.Filter.Lt(x => x.ProjectionVersion, bson.ProjectionVersion),
            bson: bson,
            extractVersion: existing => existing.ProjectionVersion,
            cancellationToken: cancellationToken);
    }

    /// <inheritdoc />
    public async Task UpsertReservationAsync(
        InventoryReservationDocument document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        var bson = MongoInventoryReservationDocument.From(document);
        var collection = GetReservationCollection();
        await UpsertMonotonicAsync(
            collection,
            collectionLabel: "reservation",
            key: bson.OrderId,
            incomingVersion: bson.ProjectionVersion,
            idFilter: Builders<MongoInventoryReservationDocument>.Filter.Eq(x => x.OrderId, bson.OrderId),
            versionFilter: Builders<MongoInventoryReservationDocument>.Filter.Lt(x => x.ProjectionVersion, bson.ProjectionVersion),
            bson: bson,
            extractVersion: existing => existing.ProjectionVersion,
            cancellationToken: cancellationToken);
    }

    private async Task UpsertMonotonicAsync<TDocument>(
        IMongoCollection<TDocument> collection,
        string collectionLabel,
        string key,
        long incomingVersion,
        FilterDefinition<TDocument> idFilter,
        FilterDefinition<TDocument> versionFilter,
        TDocument bson,
        Func<TDocument, long> extractVersion,
        CancellationToken cancellationToken)
    {
        var conditionalFilter = Builders<TDocument>.Filter.And(idFilter, versionFilter);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await collection.ReplaceOneAsync(
                    conditionalFilter,
                    bson,
                    new ReplaceOptions { IsUpsert = true },
                    cancellationToken);

                sw.Stop();
                metrics.RecordOperation(collectionLabel, "upsert", "success", sw.Elapsed.TotalMilliseconds);
                return;
            }
            catch (MongoWriteException exception) when (exception.WriteError?.Code == DuplicateKeyErrorCode)
            {
                // При конкурентном первом upsert перечитываем фактическую версию документа:
                // если сохранённая версия младше входящей — повторяем условную замену (без потери свежего снимка).
                if (attempt == 0)
                {
                    var existing = await collection.Find(idFilter).FirstOrDefaultAsync(cancellationToken);
                    if (existing is not null && extractVersion(existing) < incomingVersion)
                    {
                        metrics.RecordOperation(collectionLabel, "upsert", "duplicate_key_retry");
                        continue;
                    }
                }

                sw.Stop();
                metrics.RecordOperation(collectionLabel, "upsert", "stale_skipped", sw.Elapsed.TotalMilliseconds);
                InventoryMongoLog.StaleProjectionSkipped(logger, collectionLabel, key, incomingVersion);
                return;
            }
        }
    }

    /// <inheritdoc />
    public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
    {
        var options = optionsMonitor.CurrentValue;
        var stockCollection = GetStockCollection();
        var reservationCollection = GetReservationCollection();

        await stockCollection.Indexes.CreateOneAsync(
            new CreateIndexModel<MongoInventoryStockDocument>(
                Builders<MongoInventoryStockDocument>.IndexKeys.Ascending(x => x.Available),
                new CreateIndexOptions { Name = "idx_inventory_stock_available" }),
            cancellationToken: cancellationToken);

        await reservationCollection.Indexes.CreateOneAsync(
            new CreateIndexModel<MongoInventoryReservationDocument>(
                Builders<MongoInventoryReservationDocument>.IndexKeys
                    .Ascending(x => x.Status)
                    .Ascending(x => x.ExpiresAtUtc),
                new CreateIndexOptions { Name = "idx_inventory_reservation_status_expires" }),
            cancellationToken: cancellationToken);

        metrics.RecordOperation("all", "indexes", "success");
        InventoryMongoLog.IndexesEnsured(logger, options.DatabaseName, options.StockCollectionName, options.ReservationCollectionName);
    }

    /// <inheritdoc />
    public async Task<bool> CheckAsync(CancellationToken cancellationToken = default)
    {
        var database = GetDatabase();
        _ = await database.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: cancellationToken);
        return true;
    }

    /// <summary>
    /// Формирует настройки клиента MongoDB из <see cref="InventoryMongoOptions"/>.
    /// </summary>
    /// <param name="options">Провалидированные параметры MongoDB.</param>
    /// <returns>Готовый <see cref="MongoClientSettings"/>.</returns>
    public static MongoClientSettings CreateClientSettings(InventoryMongoOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var settings = MongoClientSettings.FromConnectionString(options.ConnectionString);
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(options.ServerSelectionTimeoutSeconds);
        settings.MaxConnectionPoolSize = options.MaxConnectionPoolSize;
        settings.MinConnectionPoolSize = Math.Min(options.MinConnectionPoolSize, options.MaxConnectionPoolSize);
        settings.ConnectTimeout = TimeSpan.FromSeconds(options.ConnectTimeoutSeconds);
        settings.SocketTimeout = TimeSpan.FromSeconds(options.SocketTimeoutSeconds);
        settings.WriteConcern = ResolveWriteConcern(options.WriteConcernMode);
        settings.ReadPreference = ResolveReadPreference(options.ReadPreferenceMode, options.MaxStalenessSeconds);
        return settings;
    }

    private static WriteConcern ResolveWriteConcern(string mode) =>
        mode.Trim().ToLowerInvariant() switch
        {
            "majority" => WriteConcern.WMajority.With(journal: true),
            "w1" => WriteConcern.W1,
            "acknowledged" => WriteConcern.Acknowledged,
            _ => WriteConcern.WMajority.With(journal: true)
        };

    private static ReadPreference ResolveReadPreference(string mode, int maxStalenessSeconds)
    {
        var staleness = TimeSpan.FromSeconds(Math.Max(90, maxStalenessSeconds));
        return mode.Trim().ToLowerInvariant() switch
        {
            "primarypreferred" => new ReadPreference(ReadPreferenceMode.PrimaryPreferred, maxStaleness: staleness),
            "secondarypreferred" => new ReadPreference(ReadPreferenceMode.SecondaryPreferred, maxStaleness: staleness),
            "secondary" => new ReadPreference(ReadPreferenceMode.Secondary, maxStaleness: staleness),
            _ => ReadPreference.Primary
        };
    }

    private IMongoClient CreateMongoClient() => new MongoClient(CreateClientSettings(optionsMonitor.CurrentValue));

    private IMongoDatabase GetDatabase() => clientLazy.Value.GetDatabase(optionsMonitor.CurrentValue.DatabaseName);

    private IMongoCollection<MongoInventoryStockDocument> GetStockCollection() =>
        GetDatabase().GetCollection<MongoInventoryStockDocument>(optionsMonitor.CurrentValue.StockCollectionName);

    private IMongoCollection<MongoInventoryReservationDocument> GetReservationCollection() =>
        GetDatabase().GetCollection<MongoInventoryReservationDocument>(optionsMonitor.CurrentValue.ReservationCollectionName);

    /// <inheritdoc />
    public void Dispose()
    {
        if (ownsClient && clientLazy.IsValueCreated && clientLazy.Value is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
