using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Search;
using ProductsFlow.Kernel.Domain.Pagination;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Адаптер полнотекстового поиска и индексации OpenSearch с полным паритетом Python <c>opensearch.py</c>:
/// мультиязычный анализ (<c>name.ru^3</c>, <c>name.en^3</c>, <c>description.ru</c>, <c>description.en</c>, <c>fuzziness: AUTO</c>),
/// независимые версии товара и владельца, zero-downtime переиндексация через переключение alias и <c>search_after</c>.
/// </summary>
public sealed class OpenSearchProductSearch(
    HttpClient httpClient,
    ISearchCursorCodec cursorCodec,
    IOptionsMonitor<CatalogSearchOptions> optionsMonitor,
    CatalogSearchMetrics metrics,
    TimeProvider clock) : IProductSearchReader, IProductSearchReindexer
{
    private readonly SemaphoreSlim ensureIndexLock = new(1, 1);
    private volatile bool indexReady;
    private string? reindexTarget;

    private string IndexAlias => optionsMonitor.CurrentValue.IndexAlias;
    private string RebuildAlias => $"{IndexAlias}-rebuild";

    /// <inheritdoc />
    public async Task<Page<ProductView>> SearchAsync(
        ProductSearchCriteria criteria,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        var startedAt = Stopwatch.GetTimestamp();
        var bodyBytes = BuildSearchRequestBody(criteria);
        try
        {
            using var content = new ByteArrayContent(bodyBytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            using var response = await httpClient.PostAsync(
                $"/{Uri.EscapeDataString(IndexAlias)}/_search",
                content,
                cancellationToken);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                metrics.RecordOpenSearch("search", "ok", Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                return new Page<ProductView>(Array.Empty<ProductView>(), new PageInfo(null, null, false, false));
            }

            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            var page = ParseSearchResponse(payload, criteria.Sort, criteria.Limit);
            metrics.RecordOpenSearch("search", "ok", Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            return page;
        }
        catch
        {
            metrics.RecordOpenSearch("search", "error", Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            throw;
        }
    }

    /// <inheritdoc />
    public Task IndexAsync(ProductSearchSnapshot snapshot, bool ownerIsActive,
        CancellationToken cancellationToken = default) =>
        IndexAsync(snapshot, ownerIsActive, 0, cancellationToken);

    /// <inheritdoc />
    public async Task IndexAsync(ProductSearchSnapshot snapshot, bool ownerIsActive,
        long ownerVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await EnsureIndexAsync(cancellationToken);

        var body = BuildProductUpdate(snapshot, ownerIsActive, ownerVersion,
            snapshot.ProductId, snapshot.UserId, snapshot.SearchRevision, snapshot.TenantId);
        await WriteProductAsync(IndexAlias, snapshot.ProductId, body, isAlias: true, ignoreMissing: false,
            cancellationToken);
        await WriteProductAsync(RebuildAlias, snapshot.ProductId, body, isAlias: true, ignoreMissing: true,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task IndexRebuildAsync(
        ProductSearchSnapshot snapshot,
        bool ownerIsActive,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var target = Volatile.Read(ref this.reindexTarget)
                     ?? throw new InvalidOperationException("Search reindex has not been started.");

        var body = BuildProductUpdate(snapshot, ownerIsActive, 0,
            snapshot.ProductId, snapshot.UserId, snapshot.SearchRevision, snapshot.TenantId);
        return WriteProductAsync(target, snapshot.ProductId, body, isAlias: false, ignoreMissing: false,
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task BeginReindexAsync(CancellationToken cancellationToken = default)
    {
        await EnsureIndexAsync(cancellationToken);
        if (Volatile.Read(ref this.reindexTarget) is not null)
        {
            throw new InvalidOperationException("Search reindex is already running.");
        }

        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            var stamp = clock.GetUtcNow().UtcDateTime.ToString("yyyyMMddHHmmssffffff", CultureInfo.InvariantCulture);
            var target = $"{IndexAlias}-v{stamp}";

            using (var createContent = CreateJsonContent(BuildIndexDefinitionJson()))
            using (var createResponse = await httpClient.PutAsync(
                       $"/{Uri.EscapeDataString(target)}",
                       createContent,
                       cancellationToken))
            {
                createResponse.EnsureSuccessStatusCode();
            }

            var mirrorPayload = $$$"""{"actions":[{"add":{"index":"{{{target}}}","alias":"{{{RebuildAlias}}}"}}]}""";
            using (var aliasContent = CreateJsonContent(mirrorPayload))
            using (var aliasResponse = await httpClient.PostAsync("/_aliases", aliasContent, cancellationToken))
            {
                aliasResponse.EnsureSuccessStatusCode();
            }

            Volatile.Write(ref this.reindexTarget, target);
            metrics.RecordOpenSearch("reindex", "ok", Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
        }
        catch
        {
            metrics.RecordOpenSearch("reindex", "error", Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task CompleteReindexAsync(CancellationToken cancellationToken = default)
    {
        var target = Volatile.Read(ref this.reindexTarget)
                     ?? throw new InvalidOperationException("Search reindex has not been started.");

        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            var swapPayload =
                $$$"""{"actions":[{"remove":{"index":"*","alias":"{{{IndexAlias}}}"}},{"add":{"index":"{{{target}}}","alias":"{{{IndexAlias}}}"}},{"remove":{"index":"{{{target}}}","alias":"{{{RebuildAlias}}}"}}]}""";
            using var aliasContent = CreateJsonContent(swapPayload);
            using var response = await httpClient.PostAsync("/_aliases", aliasContent, cancellationToken);
            response.EnsureSuccessStatusCode();

            Volatile.Write(ref this.reindexTarget, null);
            metrics.RecordOpenSearch("reindex", "ok", Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
        }
        catch
        {
            metrics.RecordOpenSearch("reindex", "error", Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task DeleteAsync(
        ProductSearchTombstone tombstone,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tombstone);

        await EnsureIndexAsync(cancellationToken);
        var body = BuildProductUpdate(null, false, 0, tombstone.ProductId, tombstone.UserId, tombstone.SearchRevision,
            tombstone.TenantId);
        await WriteProductAsync(IndexAlias, tombstone.ProductId, body, isAlias: true, ignoreMissing: false,
            cancellationToken);
        await WriteProductAsync(RebuildAlias, tombstone.ProductId, body, isAlias: true, ignoreMissing: true,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task SetOwnerActiveAsync(Guid userId, bool isActive, CancellationToken cancellationToken = default) =>
        SetOwnerActiveAsync(userId, isActive, 0, cancellationToken);

    /// <inheritdoc />
    public async Task SetOwnerActiveAsync(
        Guid userId,
        bool isActive,
        long ownerVersion,
        CancellationToken cancellationToken = default)
    {
        var activeLiteral = isActive ? "true" : "false";
        var payload =
            $$$"""{"query":{"term":{"user_id":"{{{userId:D}}}"}},"script":{"source":"if (ctx._source.owner_version == null || ctx._source.owner_version < params.version) { ctx._source.owner_is_active = params.is_active; ctx._source.owner_version = params.version; } else { ctx.op = 'noop'; }","lang":"painless","params":{"is_active":{{{activeLiteral}}},"version":{{{ownerVersion.ToString(CultureInfo.InvariantCulture)}}} } } }""";

        string[] targets = [IndexAlias, RebuildAlias];
        for (var index = 0; index < targets.Length; index++)
        {
            var startedAt = Stopwatch.GetTimestamp();
            try
            {
                var target = Uri.EscapeDataString(targets[index]);
                using var refresh = await httpClient.PostAsync($"/{target}/_refresh", null, cancellationToken);
                if (refresh.StatusCode == HttpStatusCode.NotFound)
                {
                    continue;
                }

                refresh.EnsureSuccessStatusCode();
                using var content = CreateJsonContent(payload);
                using var response = await httpClient.PostAsync(
                    $"/{target}/_update_by_query?conflicts=proceed&refresh=true",
                    content,
                    cancellationToken);

                if (response.StatusCode != HttpStatusCode.NotFound)
                {
                    response.EnsureSuccessStatusCode();
                    using var result = await JsonDocument.ParseAsync(
                        await response.Content.ReadAsStreamAsync(cancellationToken),
                        cancellationToken: cancellationToken);
                    var outcome = result.RootElement;
                    if ((outcome.TryGetProperty("timed_out", out var timedOut) && timedOut.GetBoolean())
                        || (outcome.TryGetProperty("version_conflicts", out var conflicts) && conflicts.GetInt64() > 0)
                        || (outcome.TryGetProperty("failures", out var failures) && failures.GetArrayLength() > 0))
                    {
                        throw new InvalidOperationException(
                            "OpenSearch owner projection finished with unapplied documents.");
                    }
                }

                metrics.RecordOpenSearch("update_owner", "ok", Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            }
            catch
            {
                metrics.RecordOpenSearch("update_owner", "error",
                    Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                throw;
            }
        }
    }

    private const string ApplyProductScript = """
                                              if (ctx._source.search_revision != null && ctx._source.tenant_id != params.tenant_id) {
                                                  ctx.op = 'none';
                                                  return;
                                              }
                                              boolean changed = false;
                                              if (ctx._source.search_revision == null || ctx._source.search_revision < params.revision) {
                                                  def ownerActivity = ctx._source.owner_is_active;
                                                  ctx._source.putAll(params.product);
                                                  if (params.tenant_id != null) { ctx._source.tenant_id = params.tenant_id; }
                                                  if (ownerActivity != null) { ctx._source.owner_is_active = ownerActivity; }
                                                  ctx._source.search_revision = params.revision;
                                                  changed = true;
                                              }
                                              if (params.has_owner && (ctx._source.owner_version == null || ctx._source.owner_version < params.owner_version)) {
                                                  ctx._source.owner_version = params.owner_version;
                                                  ctx._source.owner_is_active = params.owner_active;
                                                  changed = true;
                                              }
                                              if (!changed) { ctx.op = 'none'; }
                                              """;

    private static byte[] BuildProductUpdate(ProductSearchSnapshot? snapshot, bool ownerIsActive, long ownerVersion,
        Guid productId, Guid ownerId, int revision, Guid? tenantId)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteBoolean("scripted_upsert", true);
        writer.WriteStartObject("upsert");
        writer.WriteEndObject();
        writer.WriteStartObject("script");
        writer.WriteString("lang", "painless");
        writer.WriteString("source", ApplyProductScript);
        writer.WriteStartObject("params");
        writer.WriteNumber("revision", revision);
        if (tenantId.HasValue)
        {
            writer.WriteString("tenant_id", tenantId.Value);
        }
        else
        {
            writer.WriteNull("tenant_id");
        }

        writer.WriteNumber("owner_version", ownerVersion);
        writer.WriteBoolean("owner_active", ownerIsActive);
        writer.WriteBoolean("has_owner", snapshot is not null);
        writer.WritePropertyName("product");
        if (snapshot is null)
        {
            writer.WriteStartObject();
            writer.WriteString("id", productId);
            writer.WriteString("user_id", ownerId);
            writer.WriteBoolean("is_active", false);
            writer.WriteEndObject();
        }
        else
        {
            var document = new OpenSearchProductDocument(
                productId, ownerId, snapshot.Name, snapshot.Description, snapshot.Category,
                snapshot.Price, snapshot.IsActive, OwnerIsActive: false, snapshot.CreatedAtUtc.ToUniversalTime());
            JsonSerializer.Serialize(writer, document, CatalogSearchJsonContext.Default.OpenSearchProductDocument);
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    private async Task WriteProductAsync(string target, Guid productId, byte[] body, bool isAlias, bool ignoreMissing,
        CancellationToken cancellationToken)
    {
        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            using var content = new ByteArrayContent(body);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            var path = $"/{Uri.EscapeDataString(target)}/_update/{productId:D}?retry_on_conflict=3";
            if (isAlias)
            {
                path += "&require_alias=true";
            }

            using var response = await httpClient.PostAsync(path, content, cancellationToken);
            if (!ignoreMissing || response.StatusCode != HttpStatusCode.NotFound)
            {
                response.EnsureSuccessStatusCode();
            }

            metrics.RecordOpenSearch("index", "ok", Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
        }
        catch
        {
            metrics.RecordOpenSearch("index", "error", Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            throw;
        }
    }

    private async Task EnsureIndexAsync(CancellationToken cancellationToken)
    {
        if (this.indexReady)
        {
            return;
        }

        await this.ensureIndexLock.WaitAsync(cancellationToken);
        try
        {
            if (this.indexReady)
            {
                return;
            }

            var concreteIndex = $"{IndexAlias}-v1";
            using var createContent = CreateJsonContent(BuildIndexDefinitionJson());
            using var response = await httpClient.PutAsync(
                $"/{Uri.EscapeDataString(concreteIndex)}",
                createContent,
                cancellationToken);

            if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created)
            {
                var aliasPayload =
                    $$$"""{"actions":[{"add":{"index":"{{{concreteIndex}}}","alias":"{{{IndexAlias}}}"}}]}""";
                using var aliasContent = CreateJsonContent(aliasPayload);
                using var aliasResponse = await httpClient.PostAsync("/_aliases", aliasContent, cancellationToken);
                aliasResponse.EnsureSuccessStatusCode();
                this.indexReady = true;
                return;
            }

            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (body.Contains("resource_already_exists_exception", StringComparison.Ordinal))
                {
                    // An index created by an earlier release needs the keyword mapping before its first tenant write.
                    using var mapping = CreateJsonContent("""{"properties":{"tenant_id":{"type":"keyword"}}}""");
                    using var mappingResponse = await httpClient.PutAsync(
                        $"/{Uri.EscapeDataString(IndexAlias)}/_mapping", mapping, cancellationToken);
                    mappingResponse.EnsureSuccessStatusCode();
                    this.indexReady = true;
                    return;
                }
            }

            response.EnsureSuccessStatusCode();
        }
        finally
        {
            this.ensureIndexLock.Release();
        }
    }

    private static byte[] BuildSearchRequestBody(ProductSearchCriteria criteria)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteNumber("size"u8, criteria.Limit + 1);

        writer.WritePropertyName("query"u8);
        writer.WriteStartObject();
        writer.WritePropertyName("bool"u8);
        writer.WriteStartObject();

        writer.WritePropertyName("filter"u8);
        writer.WriteStartArray();

        if (criteria.TenantId is { } tenantId)
        {
            writer.WriteStartObject();
            writer.WriteStartObject("term"u8);
            writer.WriteString("tenant_id"u8, tenantId);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteStartObject();
        writer.WritePropertyName("term"u8);
        writer.WriteStartObject();
        writer.WriteBoolean("is_active"u8, true);
        writer.WriteEndObject();
        writer.WriteEndObject();

        writer.WriteStartObject();
        writer.WritePropertyName("term"u8);
        writer.WriteStartObject();
        writer.WriteBoolean("owner_is_active"u8, true);
        writer.WriteEndObject();
        writer.WriteEndObject();

        if (!string.IsNullOrWhiteSpace(criteria.Category))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("term"u8);
            writer.WriteStartObject();
            writer.WriteString("category"u8, criteria.Category);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        if (criteria.MinPrice.HasValue || criteria.MaxPrice.HasValue)
        {
            writer.WriteStartObject();
            writer.WritePropertyName("range"u8);
            writer.WriteStartObject();
            writer.WritePropertyName("price"u8);
            writer.WriteStartObject();
            if (criteria.MinPrice.HasValue)
            {
                writer.WriteNumber("gte"u8, criteria.MinPrice.Value);
            }

            if (criteria.MaxPrice.HasValue)
            {
                writer.WriteNumber("lte"u8, criteria.MaxPrice.Value);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        if (!string.IsNullOrWhiteSpace(criteria.Query))
        {
            writer.WritePropertyName("must"u8);
            writer.WriteStartArray();
            writer.WriteStartObject();
            writer.WritePropertyName("multi_match"u8);
            writer.WriteStartObject();
            writer.WriteString("query"u8, criteria.Query);
            writer.WritePropertyName("fields"u8);
            writer.WriteStartArray();
            writer.WriteStringValue("name.ru^3"u8);
            writer.WriteStringValue("name.en^3"u8);
            writer.WriteStringValue("description.ru"u8);
            writer.WriteStringValue("description.en"u8);
            writer.WriteEndArray();
            writer.WriteString("fuzziness"u8, "AUTO"u8);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndArray();
        }

        writer.WriteEndObject();
        writer.WriteEndObject();

        writer.WritePropertyName("sort"u8);
        writer.WriteStartArray();
        WritePrimarySortClause(writer, criteria.Sort);
        writer.WriteStartObject();
        writer.WriteString("id"u8, "asc"u8);
        writer.WriteEndObject();
        writer.WriteEndArray();

        if (criteria.Cursor is { } cursor)
        {
            writer.WritePropertyName("search_after"u8);
            writer.WriteStartArray();
            writer.WriteNumberValue(cursor.SortValue);
            writer.WriteStringValue(cursor.ProductId.ToString("D"));
            writer.WriteEndArray();
        }

        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    private static void WritePrimarySortClause(Utf8JsonWriter writer, SearchSortOption sort)
    {
        writer.WriteStartObject();
        switch (sort)
        {
            case SearchSortOption.Relevance:
                writer.WriteString("_score"u8, "desc"u8);
                break;
            case SearchSortOption.PriceAsc:
                writer.WriteString("price"u8, "asc"u8);
                break;
            case SearchSortOption.PriceDesc:
                writer.WriteString("price"u8, "desc"u8);
                break;
            case SearchSortOption.Newest:
                writer.WriteString("created_at"u8, "desc"u8);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(sort));
        }

        writer.WriteEndObject();
    }

    private Page<ProductView> ParseSearchResponse(byte[] payload, SearchSortOption sort, int limit)
    {
        using var document = JsonDocument.Parse(payload);
        var hitsArray = document.RootElement.GetProperty("hits").GetProperty("hits");
        var totalReturned = hitsArray.GetArrayLength();
        var hasMore = totalReturned > limit;
        var count = Math.Min(totalReturned, limit);

        var items = new ProductView[count];
        JsonElement lastHit = default;

        for (var index = 0; index < count; index++)
        {
            var hit = hitsArray[index];
            lastHit = hit;
            var source = hit.GetProperty("_source");
            items[index] = new ProductView(
                Id: source.GetProperty("id").GetGuid(),
                Name: source.GetProperty("name").GetString() ?? string.Empty,
                Description: source.GetProperty("description").GetString() ?? string.Empty,
                Price: source.GetProperty("price").GetDecimal(),
                Category: source.GetProperty("category").GetString() ?? string.Empty,
                UserId: source.GetProperty("user_id").GetGuid(),
                IsActive: source.GetProperty("is_active").GetBoolean());
        }

        string? nextCursor = null;
        if (hasMore && count > 0)
        {
            var sortValues = lastHit.GetProperty("sort");
            var sortValue = sortValues[0].GetDouble();
            var productId = Guid.Parse(sortValues[1].GetString()!);
            nextCursor = cursorCodec.Encode(new SearchCursor(sort, sortValue, productId));
        }

        return new Page<ProductView>(items, new PageInfo(nextCursor, null, hasMore, false));
    }

    private static string BuildIndexDefinitionJson()
    {
        return """
               {
                 "settings": {
                   "number_of_shards": 1,
                   "number_of_replicas": 0,
                   "analysis": {
                     "normalizer": {
                       "lowercase": { "type": "custom", "filter": ["lowercase"] }
                     }
                   }
                 },
                 "mappings": {
                   "properties": {
                     "name": {
                       "type": "text",
                       "fields": {
                         "ru": { "type": "text", "analyzer": "russian" },
                         "en": { "type": "text", "analyzer": "english" }
                       }
                     },
                     "description": {
                       "type": "text",
                       "fields": {
                         "ru": { "type": "text", "analyzer": "russian" },
                         "en": { "type": "text", "analyzer": "english" }
                       }
                     },
                     "id": { "type": "keyword" },
                     "user_id": { "type": "keyword" },
                     "category": { "type": "keyword", "normalizer": "lowercase" },
                     "price": { "type": "double" },
                     "tenant_id": { "type": "keyword" },
                     "is_active": { "type": "boolean" },
                     "owner_is_active": { "type": "boolean" },
                     "owner_version": { "type": "long" },
                     "search_revision": { "type": "integer" },
                     "created_at": { "type": "date" }
                   }
                 }
               }
               """;
    }

    private static StringContent CreateJsonContent(string json)
    {
        return new StringContent(json, Encoding.UTF8, "application/json");
    }
}
