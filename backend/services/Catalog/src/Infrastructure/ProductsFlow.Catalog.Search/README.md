# ProductsFlow.Catalog.Search — Памятка слоя

Инфраструктурный адаптер полнотекстового поиска (**OpenSearch**) и распределённого кэша первой страницы (**Redis** как `Scrutor`-декоратор) для микросервиса `Catalog`.

Реализует узкие интерфейсы `IProductSearchReader`, `IProductSearchIndexer` и `IProductSearchReindexer` из `Catalog.Application` с полным функциональным паритетом с исходным Python-сервисом (`opensearch.py`), защитой от **Cache Stampede (Thundering Herd)**, строгим режимом **Fail-Open**, Source-Gen JSON и observability-метриками OpenTelemetry/Prometheus.

---

## Структура слоя

```text
ProductsFlow.Catalog.Search/
├── Inject.cs                                              # AddCatalogSearch: SocketsHttpHandler + Singleton IConnectionMultiplexer + Scrutor Decorate
├── CatalogSearchOptions.cs                                # OpenSearchAddress, IndexAlias, RedisConnectionString, FirstPageCacheTtlSeconds (60s)
├── OpenSearchProductSearch.cs                             # IProductSearchReader + IProductSearchIndexer + IProductSearchReindexer (ru/en, alias swap)
├── CachedProductSearchReader.cs                           # Scrutor-декоратор: кэш 1-й стр. (TTL 60s), Single-Flight, fail-open, без presigned URL
├── SearchSingleFlightCoordinator.cs                       # Singleton-координатор Single-Flight (ConcurrentDictionary<string, Lazy<Task>>)
├── SearchCacheKeyBuilder.cs                               # Канонический ключ SHA-256 через SHA256.HashData + stackalloc byte[32]
├── ISearchCacheStore.cs                                   # Абстракция кэша + RedisSearchCacheStore (поверх Singleton IConnectionMultiplexer)
├── CatalogSearchJsonContext.cs                            # [JsonSerializable] Source Generator для Redis DTO и OpenSearch документов
├── CatalogSearchMetrics.cs                                # Meter: catalog.search.cache.requests + catalog.opensearch.duration_ms (TagList)
└── CatalogSearchLog.cs                                    # [LoggerMessage] Source Generator для предупреждений fail-open и реиндексации
```

---

## Жёсткие правила слоя

1. **Прозрачное кэширование через Decorator (`Scrutor`):** `Catalog.Application` и `SearchProductsQueryHandler` знают только узкий интерфейс `IProductSearchReader` и **ничего не знают про Redis**. Кэш подключается снаружи в [`Inject.cs`](Inject.cs) одной строкой `services.Decorate<IProductSearchReader, CachedProductSearchReader>()`.
2. **Строгий запрет кэширования presigned URL изображений в Redis:** в кэше лежат только метаданные карточек (`ProductView` с `ImageUrl = null`) и `PageInfo`. Короткоживущие подписанные ссылки MinIO/S3 доклеиваются **поверх кэша** в `SearchProductsQueryHandler` локально на CPU через `ValueTask<string>` — поэтому клиент никогда не получит протухшую S3-ссылку с `403 Expired`.
3. **Кэшируется только 1-я страница (`Cursor is null`):** запросы пагинации с курсором (`search_after`) всегда идут напрямую в OpenSearch (`result = bypass`), чтобы не размывать память Redis редко посещаемыми хвостами страниц 2..500.
4. **Строгий режим Fail-Open для Redis:** Redis — ускоритель чтения, а **не** критическая зависимость! Любой сетевой сбой, таймаут или повреждённый JSON в Redis логируется через `[LoggerMessage]`, отмечается метрикой `result = error` и прозрачно откатывается к прямому вызову OpenSearch.
5. **Single-Flight состояние живёт строго в `Singleton`:** словарь активных запросов вынесен в [`SearchSingleFlightCoordinator`](SearchSingleFlightCoordinator.cs) (`Singleton`), а не внутрь `Transient`-декоратора.

---

## Теоретическая основа слоя

### 1. Полнотекстовый поиск OpenSearch: инвертированный индекс, анализаторы `ru`/`en` и `search_after`

Реляционный `LIKE '%телефон%'` не использует B-Tree индекс и выполняет полный `Seq Scan` таблицы, не умея учитывать морфологию (стемминг «телефоны» ↔ «телефон») и опечатки. **OpenSearch** (на движке Apache Lucene) строит **инвертированный индекс (Inverted Index)** — словарь нормализованных термов со списками документов и позиций.

В [`OpenSearchProductSearch.cs`](OpenSearchProductSearch.cs) воспроизведён полный паритет с эталонным `opensearch.py`:
- **Мультиязычные субанализаторы:** для `name` и `description` настроены мультиполя `ru` (`russian` analyzer: стемминг и стоп-слова русского языка) и `en` (`english` analyzer), а для `category` — keyword с `lowercase`-нормализатором (точное совпадение без учёта регистра).
- **Бустинг полей и нечёткий поиск:**
  ```json
  "multi_match": {
    "query": "...",
    "fields": ["name.ru^3", "name.en^3", "description.ru", "description.en"],
    "fuzziness": "AUTO"
  }
  ```
  Совпадение в названии товара весит в **3 раза выше (`^3`)**, чем в описании, а `fuzziness: AUTO` прощает опечатки (расстояние Левенштейна 1–2 в зависимости от длины слова).
- **Почему `search_after` вместо `from / size`:** при глубокой пагинации `from: 10000, size: 20` каждый шард OpenSearch обязан отсортировать и вернуть координатору **10 020 документов**, после чего координатор смержит их в куче JVM и выбросит 10 000! На больших объёмах это взрывает JVM Heap и вызывает OOM. Пагинация **`search_after`** с детерминированным tie-breaker по `_id` работает за константную память независимо от глубины страницы.

### 2. Идемпотентная индексация при out-of-order событиях: `version_type=external_gte`

В распределённой системе события из RabbitMQ могут доставляться в нарушенном порядке (`SearchRevision = 7` дойдёт раньше `SearchRevision = 6`) или дублироваться.
- При индексации и удалении документа мы передаём в OpenSearch монотонный счётчик агрегата:
  ```text
  PUT /{index}/_doc/{productId}?version={searchRevision}&version_type=external_gte
  DELETE /{index}/_doc/{productId}?version={searchRevision}&version_type=external_gte
  ```
- OpenSearch атомарно сравнивает `incomingVersion >= storedVersion`:
  - если пришло более старое событие (`6 < 7`), OpenSearch возвращает **`409 Conflict`** — для нас это **идемпотентный успех** (документ уже новее, старое событие безопасно отбрасывается);
  - при удалении уже удалённого или несуществующего документа **`404 Not Found`** (и `409 Conflict`) также трактуется как **идемпотентный успех**.
- При блокировке/разблокировке продавца (`SetOwnerActiveAsync`) выполняется массовое обновление **`POST /{index}/_update_by_query?conflicts=proceed`** с Painless-скриптом по `user_id` — один запрос обновляет `owner_is_active` у всех товаров владельца без выгрузки тысяч документов в C#.

### 3. Zero-Downtime переиндексация через Alias Swap и Dual-Write Mirror

В OpenSearch **невозможно изменить маппинг существующего поля** (например, поменять анализатор или тип поля) на лету. Наивный `DELETE index → CREATE index → reindex` оставляет пользователей с пустым поиском на минуты или часы!

**Наш протокол Zero-Downtime Alias Swap (`IProductSearchReindexer`):**
1. **`BeginReindexAsync()`:** создаёт новый физический индекс `catalog-products-v{yyyyMMddHHmmssfff}` с актуальным маппингом и вешает на него временный mirror-alias **`catalog-products-rebuild`**.
2. **Dual-Write во время пересборки:** пока воркер массово наполняет новый индекс через `IndexRebuildAsync(...)`, живой поток событий (`IndexAsync` / `DeleteAsync` / `SetOwnerActiveAsync`) **прозрачно зеркалирует мутации в оба алиаса** (`catalog-products` и `catalog-products-rebuild`) — ни одно изменение во время долгой переиндексации не потеряется!
3. **`CompleteReindexAsync()`:** выполняет **один атомарный `POST /_aliases`**, который за долю миллисекунды переключает продуктовый алиас `catalog-products` на новый физический индекс, снимает `catalog-products-rebuild` и удаляет старый индекс. Поиск пользователей не прерывается ни на миллисекунду!

### 4. Cache Stampede (Thundering Herd) и паттерн Single-Flight Coalescing

Представьте, что запрос «айфон» на 1-й странице каталога популярен и приходит 200 раз в секунду. Через 60 секунд ключ в Redis истекает (TTL expired):
- **Без защиты:** все 200 одновременных запросов видят `cache miss` и **одновременно бьют в OpenSearch** с одним и тем же тяжёлым `multi_match` + `fuzziness` запросом → CPU кластера OpenSearch улетает в 100%, начинается каскадный таймаут (**эффект «бегущего стада» — Thundering Herd / Cache Stampede**).
- **С Single-Flight Coalescing ([`SearchSingleFlightCoordinator.cs`](SearchSingleFlightCoordinator.cs)):**
  1. Все 200 запросов вычисляют одинаковый канонический ключ кэша `catalog:search:v1:{sha256}`.
  2. `ConcurrentDictionary<string, Lazy<Task<Page<ProductView>>>>.GetOrAdd(...)` гарантирует через **`LazyThreadSafetyMode.ExecutionAndPublication`**, что фабрика вызова OpenSearch запустится **строго 1 раз**.
  3. Запрос №1 реально идёт в OpenSearch и сохраняет результат в Redis (TTL 60s), а **запросы №2..200 просто асинхронно ожидают ту же самую `Task`** (не блокируя потоки ThreadPool!).
  4. В блоке `finally` завершённый ключ атомарно удаляется из словаря через `inFlight.TryRemove(new KeyValuePair<string, Lazy<...>>(cacheKey, lazy))` (удаляется только именно наш `Lazy`-экземпляр — нет ABA-гонки!).

### 5. Архитектура Redis `IConnectionMultiplexer` (StackExchange.Redis)

В отличие от SQL-клиентов (где пул состоит из десятков отдельных TCP-соединений), **`StackExchange.Redis` использует одно мультиплексированное TCP-соединение** с **пипелайнингом (pipelining)**:
- Сотни параллельных `async`-запросов из разных потоков ThreadPool отправляют команды Redis в один сокет непрерывным потоком, не дожидаясь ответа на предыдущую команду (без head-of-line blocking на уровне потоков).
- Поэтому `IConnectionMultiplexer` **обязан быть `Singleton` на всё приложение**! В [`Inject.cs`](Inject.cs) задаётся `AbortOnConnectFail = false` — даже если Redis временно недоступен в момент старта пода `Host.Api`, приложение успешно запустится, будет работать в режиме **fail-open** напрямую через OpenSearch, а мультиплексор сам переподключится в фоне, когда Redis вернётся.

---

## Карта паттернов слоя

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Cache-Aside Decorator (Scrutor)** | [`CachedProductSearchReader.cs`](CachedProductSearchReader.cs) + [`Inject.cs`](Inject.cs) | Прозрачно добавляет кэш Redis поверх `IProductSearchReader`, не загрязняя `OpenSearchProductSearch` и `Catalog.Application`. |
| **Single-Flight / Request Coalescing** | [`SearchSingleFlightCoordinator.cs`](SearchSingleFlightCoordinator.cs) | Схлопывает $N$ параллельных cache-miss по одному ключу в ровно 1 запрос к OpenSearch, предотвращая Cache Stampede. |
| **Fail-Open / Graceful Degradation** | [`CachedProductSearchReader.cs`](CachedProductSearchReader.cs), `AbortOnConnectFail = false` | Падение Redis никогда не роняет поиск — запросы прозрачно обслуживаются OpenSearch. |
| **Canonical Cache Key** | [`SearchCacheKeyBuilder.cs`](SearchCacheKeyBuilder.cs) | Нормализует пробелы и регистр (`"  Phone "` → `"phone"`), повышая Cache Hit Ratio и фиксируя длину ключа (SHA-256). |
| **External Optimistic Versioning** | [`OpenSearchProductSearch.cs`](OpenSearchProductSearch.cs) (`external_gte`) | Делает индексацию и удаление полностью идемпотентными к дублям и переупорядочению событий. |
| **Blue-Green Alias Swap + Dual-Write** | [`OpenSearchProductSearch.cs`](OpenSearchProductSearch.cs) (`Begin/IndexRebuild/Complete`) | Позволяет менять маппинг OpenSearch и пересобирать индекс с нулевым простоем. |
| **Cache-Adapter Abstraction** | [`ISearchCacheStore.cs`](ISearchCacheStore.cs) + `RedisSearchCacheStore` | Изолирует детали `StackExchange.Redis` ради быстрых детерминированных unit-тестов Stampede Guard и Fail-Open. |

---

## Конструкции C# и внутреннее устройство .NET в этом слое

### 1. Ловушка DI Lifetime: почему `SearchSingleFlightCoordinator` вынесен в `Singleton`
`OpenSearchProductSearch` регистрируется через `services.AddHttpClient<OpenSearchProductSearch>(...)`, а типизированные клиенты `IHttpClientFactory` всегда имеют время жизни **`Transient`**. Когда `Scrutor` оборачивает его декоратором `CachedProductSearchReader`, декоратор наследует то же время жизни (**`Transient`**).
- Если бы `ConcurrentDictionary<string, Lazy<...>>` лежал внутри поля `CachedProductSearchReader`, каждый HTTP-запрос получал бы **новый пустой словарь**, и защита от Cache Stampede вообще бы не работала!
- Вынос словаря в **`Singleton SearchSingleFlightCoordinator`** гарантирует общую координацию для всех параллельных запросов в процессе.

### 2. `LazyThreadSafetyMode.ExecutionAndPublication` внутри `ConcurrentDictionary.GetOrAdd`
Самая известная многопоточная ловушка в .NET: метод `ConcurrentDictionary.GetOrAdd(key, valueFactory)` **НЕ гарантирует однократный вызов `valueFactory`** при гонке двух потоков (фабрика выполняется вне внутреннего бакет-лока, а лишний результат просто выбрасывается!).
- Если положить в словарь напрямую `Task<Page<ProductView>>`, при одновременном cache-miss 10 потоков всё равно отправят 10 HTTP-запросов в OpenSearch!
- Оборачивание в **`new Lazy<Task<Page<ProductView>>>(factory, LazyThreadSafetyMode.ExecutionAndPublication)`** полностью закрывает эту гонку: даже если 10 потоков создали 10 лёгких объектов `Lazy`, в словарь попадёт ровно **один** из них, и только у него одного вызов `.Value` реально запустит `factory()` (запрос к OpenSearch).

### 3. `SHA256.HashData` + `stackalloc byte[32]` + `Convert.ToHexStringLower` (Zero-Alloc Crypto)
В [`SearchCacheKeyBuilder.cs`](SearchCacheKeyBuilder.cs):
- Старый подход `using var sha = SHA256.Create(); sha.ComputeHash(Encoding.UTF8.GetBytes(...))` аллоцирует криптографический объект `SHA256` (с нативным хэндлом OpenSSL), массив входных байт и выходной `byte[32]` на каждый запрос.
- Современный .NET 9/10 one-shot API **`SHA256.HashData(utf8Span, hashBuffer)`** записывает 32-байтный дайджест прямо в **`stackalloc byte[32]`** на стеке потока (0 аллокаций хэш-буфера и 0 нативных хэндлов), а `Convert.ToHexStringLower(hashBuffer)` кодирует его в нижний регистр без промежуточного `.ToLowerInvariant()`.

### 4. `Volatile.Read` / `Volatile.Write` + `SemaphoreSlim` для кэширования существования `catalog-products-rebuild`
В [`OpenSearchProductSearch.cs`](OpenSearchProductSearch.cs) проверка наличия mirror-алиаса `catalog-products-rebuild` кэшируется на короткий интервал (чтобы не делать лишний `HEAD /_alias/catalog-products-rebuild` на каждый `IndexAsync`):
- Чтение флага выполняется через `Volatile.Read` (memory barrier без блокировки на горячем пути — гарантирует видимость записей между ядрами CPU на ARM64/x64 без `lock`).
- Обновление флага защищено `SemaphoreSlim(1, 1)` (async-совместимая блокировка, не блокирующая поток ThreadPool в отличие от `lock`).

### 5. `System.Text.Json` Source Generation (`CatalogSearchJsonContext`), `Meter`/`TagList`, `[LoggerMessage]` и `SocketsHttpHandler`
- **`CatalogSearchJsonContext`:** сериализация/десериализация кэшируемой страницы Redis и документов OpenSearch работает без runtime-рефлексии.
- **`CatalogSearchMetrics`:** записывает `catalog.search.cache.requests` (тег `result = hit|miss|bypass|error` — кардинальность всего 4!) и `catalog.opensearch.duration_ms` (тег `operation = search|index|delete|reindex`) через стековый **`TagList`** (0 аллокаций `KeyValuePair[]`).
- **`SocketsHttpHandler { PooledConnectionLifetime = 2m }`:** решает устаревание DNS узлов OpenSearch при rolling-update в Kubernetes без создания новых сокетов на каждый запрос.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **`ConcurrentDictionary.GetOrAdd(key, _ => CallOpenSearchAsync())` без `Lazy<Task>`** | `valueFactory` в `ConcurrentDictionary` может выполниться конкурентно несколько раз — Stampede всё равно пробьёт OpenSearch. | `ConcurrentDictionary<string, Lazy<Task<T>>>` с `LazyThreadSafetyMode.ExecutionAndPublication`. |
| **Хранение Single-Flight словаря внутри `Transient`-декоратора** | Каждый запрос создаёт свой пустой словарь — защита от Cache Stampede превращается в фикцию. | Выделенный `Singleton SearchSingleFlightCoordinator`. |
| **Кэширование presigned URL изображений внутри Redis** | При TTL кэша > TTL подписи или на границе истечения пользователи получают битые картинки `403 Forbidden`. | Кэшируются только данные OpenSearch; presigned URL подписываются на CPU поверх кэша через `ValueTask<string>`. |
| **Fail-Closed при падении Redis** | Временный рестарт Redis полностью останавливает публичный поиск каталога. | Строгий Fail-Open: `[LoggerMessage]` Warning + метрика `error` + прозрачный фолбэк на OpenSearch. |
| **Создание `ConnectionMultiplexer.Connect(...)` на запрос или в `Scoped`** | Быстрое исчерпание портов/сокетов и потоков IO ThreadPool Redis-клиента. | Один `Singleton IConnectionMultiplexer` с `AbortOnConnectFail = false`. |
| **Глубокая пагинация OpenSearch через `from / size`** | Сортировка `from + size` документов на каждом шарде вызывает OOM в JVM OpenSearch. | Курсорная пагинация **`search_after`** с tie-breaker по `_id`. |
| **Удаление и пересоздание индекса наживую при смене маппинга** | Даунтайм поиска и потеря событий, пришедших в момент переиндексации. | Zero-downtime Alias Swap (`catalog-products` ↔ `catalog-products-rebuild`) с dual-write. |
| **Кэширование страниц с курсором (`Cursor != null`)** | Вытесняет горячие 1-е страницы из памяти Redis (LRU thrashing) ради одноразовых переходов на страницу 17. | Кэшируется только 1-я страница (`Cursor is null`), остальные идут с `result = bypass`. |
