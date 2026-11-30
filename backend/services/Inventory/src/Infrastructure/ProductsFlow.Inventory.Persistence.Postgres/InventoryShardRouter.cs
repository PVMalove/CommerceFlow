using System.Collections.Concurrent;

namespace ProductsFlow.Inventory.Persistence.Postgres;

/// <summary>
/// Описание физического шарда записи Inventory (единый авторитетный writer на каждый SKU в фазе владения).
/// </summary>
/// <param name="ShardId">Уникальный идентификатор шарда (например, <c>shard-0</c>, <c>shard-1</c>).</param>
/// <param name="PrimaryConnectionString">Строка подключения к primary-узлу шарда.</param>
/// <param name="IsWritable">Разрешает запись; при переносе SKU старый writer переводится в <c>false</c> до открытия нового.</param>
public sealed record InventoryShardDescriptor(
    string ShardId,
    string PrimaryConnectionString,
    bool IsWritable = true);

/// <summary>
/// Версионированная карта шардирования Inventory по <c>product_id</c> с поддержкой точечного переноса SKU.
/// </summary>
/// <param name="MapVersion">Монотонная версия карты маршрутизации.</param>
/// <param name="Shards">Упорядоченный список шардов (индекс определяет кольцо хеширования).</param>
/// <param name="PinnedProducts">Опциональные явные переопределения <c>product_id → shard_id</c> для поэтапного переноса SKU.</param>
public sealed record InventoryShardMap(
    long MapVersion,
    IReadOnlyList<InventoryShardDescriptor> Shards,
    IReadOnlyDictionary<Guid, string>? PinnedProducts = null);

/// <summary>
/// Результат маршрутизации многопозиционного заказа по шардам Inventory.
/// </summary>
/// <param name="MapVersion">Версия карты маршрутизации, использованная при вычислении.</param>
/// <param name="ProductsByShard">Распределение уникальных <c>product_id</c> заказа по <c>shard_id</c>.</param>
public sealed record InventoryOrderShardPlan(
    long MapVersion,
    IReadOnlyDictionary<string, IReadOnlyList<Guid>> ProductsByShard)
{
    /// <summary>
    /// Возвращает <c>true</c>, если все позиции заказа лежат на одном шарде (координатор не требуется).
    /// </summary>
    public bool IsSingleShard => ProductsByShard.Count <= 1;

    /// <summary>
    /// Возвращает <c>true</c>, если заказ пересекает несколько шардов и требует координатора по <c>order_id</c>.
    /// </summary>
    public bool RequiresCoordinator => ProductsByShard.Count > 1;
}

/// <summary>
/// Исключение нарушения инварианта единого writer или отсутствия шарда при маршрутизации SKU.
/// </summary>
public sealed class InventoryShardRoutingException : InvalidOperationException
{
    /// <summary>
    /// Создаёт исключение маршрутизации шарда Inventory.
    /// </summary>
    /// <param name="message">Описание причины отказа маршрутизации.</param>
    public InventoryShardRoutingException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Детерминированный версионированный маршрутизатор <c>product_id → shard_id</c> для авторитетного контура записи Inventory:
/// гарантирует стабильное FNV-1a хеширование (одинаковое на всех процессах), единого writer на SKU и явное выявление
/// межшардовых заказов для координатора по <c>order_id</c>.
/// </summary>
public sealed class InventoryShardRouter
{
    private readonly object gate = new();
    private InventoryShardMap currentMap;
    private Dictionary<string, InventoryShardDescriptor> shardLookup;
    private readonly ConcurrentDictionary<Guid, string> activeWriters = new();

    /// <summary>
    /// Создаёт маршрутизатор с начальной версионированной картой шардов.
    /// </summary>
    /// <param name="initialMap">Начальная карта шардов (должна содержать минимум 1 шард и уникальные <c>ShardId</c>).</param>
    public InventoryShardRouter(InventoryShardMap initialMap)
    {
        (currentMap, shardLookup) = ValidateAndIndex(initialMap);
    }

    /// <summary>
    /// Текущая версия активной карты шардирования.
    /// </summary>
    public long CurrentMapVersion
    {
        get
        {
            lock (gate)
            {
                return currentMap.MapVersion;
            }
        }
    }

    /// <summary>
    /// Атомарно переключает карту шардирования на строго более новую версию (<c>newMap.MapVersion &gt; CurrentMapVersion</c>).
    /// </summary>
    /// <param name="nextMap">Новая версия карты шардов.</param>
    public void UpdateMap(InventoryShardMap nextMap)
    {
        var (validated, lookup) = ValidateAndIndex(nextMap);
        lock (gate)
        {
            if (validated.MapVersion <= currentMap.MapVersion)
            {
                throw new InventoryShardRoutingException(
                    $"Shard map version {validated.MapVersion} must be strictly greater than current {currentMap.MapVersion}.");
            }

            currentMap = validated;
            shardLookup = lookup;
            activeWriters.Clear();
        }
    }

    /// <summary>
    /// Возвращает авторитетный шард записи для <paramref name="productId"/> и проверяет, что шард открыт для записи.
    /// </summary>
    /// <param name="productId">Идентификатор товара (SKU).</param>
    /// <returns>Дескриптор целевого шарда и версия карты.</returns>
    public (InventoryShardDescriptor Shard, long MapVersion) ResolveForWrite(Guid productId)
    {
        if (productId == Guid.Empty)
        {
            throw new ArgumentException("ProductId must not be empty.", nameof(productId));
        }

        InventoryShardDescriptor shard;
        long version;
        lock (gate)
        {
            version = currentMap.MapVersion;
            shard = ResolveCore(productId, currentMap, shardLookup);
        }

        if (!shard.IsWritable)
        {
            throw new InventoryShardRoutingException(
                $"Shard '{shard.ShardId}' for SKU {productId:D} is fenced (read-only) during migration/failover.");
        }

        activeWriters[productId] = shard.ShardId;
        return (shard, version);
    }

    /// <summary>
    /// Вычисляет план распределения уникальных SKU заказа по шардам (в каноническом порядке <c>product_id</c>)
    /// для определения одношардового либо межшардового выполнения через координатор.
    /// </summary>
    /// <param name="productIds">Коллекция идентификаторов товаров заказа.</param>
    /// <returns>План шардирования заказа.</returns>
    public InventoryOrderShardPlan ResolveOrderShards(IEnumerable<Guid> productIds)
    {
        ArgumentNullException.ThrowIfNull(productIds);

        InventoryShardMap mapSnapshot;
        Dictionary<string, InventoryShardDescriptor> lookupSnapshot;
        lock (gate)
        {
            mapSnapshot = currentMap;
            lookupSnapshot = shardLookup;
        }

        var grouped = new Dictionary<string, List<Guid>>(StringComparer.Ordinal);
        foreach (var productId in productIds.Where(id => id != Guid.Empty).Distinct().OrderBy(id => id))
        {
            var shard = ResolveCore(productId, mapSnapshot, lookupSnapshot);
            if (!grouped.TryGetValue(shard.ShardId, out var bucket))
            {
                bucket = [];
                grouped[shard.ShardId] = bucket;
            }

            bucket.Add(productId);
        }

        var readOnly = grouped.ToDictionary(
            kvp => kvp.Key,
            kvp => (IReadOnlyList<Guid>)kvp.Value.AsReadOnly(),
            StringComparer.Ordinal);

        return new InventoryOrderShardPlan(mapSnapshot.MapVersion, readOnly);
    }

    /// <summary>
    /// Вычисляет детерминированный 64-битный хеш FNV-1a для UUID товара (не зависит от <c>string.GetHashCode</c>).
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <returns>Беззнаковый 64-битный хеш.</returns>
    public static ulong ComputeStableHash(Guid productId)
    {
        Span<byte> bytes = stackalloc byte[16];
        productId.TryWriteBytes(bytes);

        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offsetBasis;
        for (var i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= prime;
        }

        return hash;
    }

    private static InventoryShardDescriptor ResolveCore(
        Guid productId,
        InventoryShardMap map,
        Dictionary<string, InventoryShardDescriptor> lookup)
    {
        if (map.PinnedProducts is not null && map.PinnedProducts.TryGetValue(productId, out var pinnedShardId))
        {
            if (!lookup.TryGetValue(pinnedShardId, out var pinnedShard))
            {
                throw new InventoryShardRoutingException(
                    $"Pinned shard '{pinnedShardId}' for SKU {productId:D} does not exist in map v{map.MapVersion}.");
            }

            return pinnedShard;
        }

        var bucketIndex = (int)(ComputeStableHash(productId) % (ulong)map.Shards.Count);
        return map.Shards[bucketIndex];
    }

    private static (InventoryShardMap Map, Dictionary<string, InventoryShardDescriptor> Lookup) ValidateAndIndex(
        InventoryShardMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.MapVersion < 1)
        {
            throw new InventoryShardRoutingException("Shard map version must be >= 1.");
        }

        if (map.Shards is null || map.Shards.Count == 0)
        {
            throw new InventoryShardRoutingException("Shard map must contain at least one shard.");
        }

        var lookup = new Dictionary<string, InventoryShardDescriptor>(map.Shards.Count, StringComparer.Ordinal);
        foreach (var shard in map.Shards)
        {
            if (string.IsNullOrWhiteSpace(shard.ShardId))
            {
                throw new InventoryShardRoutingException("ShardId must not be empty.");
            }

            if (!lookup.TryAdd(shard.ShardId, shard))
            {
                throw new InventoryShardRoutingException($"Duplicate ShardId '{shard.ShardId}' in shard map.");
            }
        }

        if (map.PinnedProducts is not null)
        {
            foreach (var (sku, shardId) in map.PinnedProducts)
            {
                if (!lookup.ContainsKey(shardId))
                {
                    throw new InventoryShardRoutingException(
                        $"Pinned shard '{shardId}' for SKU {sku:D} is missing from shard map.");
                }
            }
        }

        return (map, lookup);
    }
}
