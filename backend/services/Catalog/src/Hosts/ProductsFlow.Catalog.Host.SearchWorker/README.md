# ProductsFlow.Catalog.Host.SearchWorker — Памятка хоста (OpenSearch Indexer)

Выделенный фоновый воркер индексации полнотекстового поиска микросервиса `Catalog`. Потребляет события `product.*.v2` и `user.*.v1` из RabbitMQ (`catalog.search-events`), поддерживает локальное состояние активности продавцов в MS SQL Server (`IOwnerSearchStateStore`) и идемпотентно обновляет индекс OpenSearch (`IProductSearchIndexer`).

---

## Структура хоста

```text
ProductsFlow.Catalog.Host.SearchWorker/
├── Program.cs                                             # Generic Host без HTTP-сервера API
├── Inject.cs                                              # AddCatalogSearchWorker: OpenSearch (без Redis!), SQL Server OwnerSearchStateStore, RabbitMQ
├── CatalogSearchWorkerOptions.cs                          # RabbitMqAddress/Credentials, QueueName ("catalog.search-events"), RetryStages, MetricsPort
├── CatalogSearchEventJsonContext.cs                       # [JsonSerializable] Source Generator для product.*.v2 (0 runtime-рефлексии, MaxDepth = 16)
├── CatalogSearchEventParser.cs                            # Валидация 64 КБ + разбор product.*.v2 и переиспользование IdentityEventParser для user.*.v1
├── CatalogSearchEventProcessor.cs                         # Политика deny-by-default для владельца + вызов IndexAsync / DeleteAsync / SetOwnerActiveAsync
├── CatalogSearchWorker.cs                                 # BackgroundService: цикл переподключения, BasicQos=1, manual ACK, Retry TTL → DLQ
└── CatalogSearchWorkerLog.cs                              # [LoggerMessage] Source Generator (без учётных данных и тел событий)
```

---

## Жёсткие правила хоста

1. **Строгий принцип Deny-by-Default без синхронных HTTP-вызовов в `Identity`:** когда приходит событие `product.created.v2` или `product.updated.v2`, воркер читает локальную таблицу `dbo.owner_search_state` (`IOwnerSearchStateStore`). Если событий от `Identity` по этому владельцу ещё не было, `ownerIsActive` считается `false` — товар индексируется скрытым и откроется мгновенно при приходе `user.registered.v1` / `user.activated.v1`.
2. **Без Redis-кэша в воркере:** в [`Inject.cs`](Inject.cs) вызывается `AddCatalogSearch(enableRedisCache: false)` — индексатор пишет напрямую в OpenSearch и не тратит сокеты на Redis.
3. **Подтверждение (`BasicAck`) строго ПОСЛЕ ответа OpenSearch:** `autoAck: false` в `RabbitMqEventSubscription` гарантирует доставку at-least-once; при перезапуске OpenSearch сообщение уходит в экспоненциальные Retry-очереди (`5s → 30s → 2m`) и лишь после исчерпания попыток — в `catalog.search-events.dlq`.
4. **Идемпотентность к out-of-order доставке:**
   - события товара и владельца защищены независимыми версиями в документе OpenSearch. Запоздалые ревизии не затирают новые, а повтор после частичного сбоя снова обновляет актуальное состояние владельца;
   - события владельцев защищены монотонным `LastAppliedOutboxId` в `IOwnerSearchStateStore.UpsertAsync`: если событие устарело (`applied == false`), массовый `_update_by_query` в OpenSearch даже не вызывается!
5. **Изоляция ответственности:** проекция в кросс-сервисную PostgreSQL Read-Model БД вынесена в отдельный 6-й хост [`Host.ReadModelWorker`](../ProductsFlow.Catalog.Host.ReadModelWorker/README.md), чтобы тяжёлые батчи или перезапуск OpenSearch не тормозили обновление витрины PostgreSQL.

---

## Теоретическая основа хоста

### 1. Почему воркер держит собственное локальное состояние владельца (`IOwnerSearchStateStore`)
Поиск OpenSearch должен возвращать только товары **активных** продавцов (`is_active == true && owner_is_active == true`).
- Если при каждом `product.updated.v2` воркер ходил бы по HTTP в `Identity`, при массовом обновлении 50 000 товаров это устроило бы DDoS на `identity-service`, а падение `Identity` парализовало бы индексацию поиска.
- Локальная таблица `dbo.owner_search_state` делает воркер полностью автономным: при изменении активности владельца (`user.deactivated.v1`) воркер атомарно обновляет watermark в `owner_search_state` и отправляет один массовый `POST /_update_by_query?conflicts=proceed` в OpenSearch.

### 2. Надёжный цикл подключения RabbitMQ (`AutomaticRecoveryEnabled = false` + `BasicQos = 1`)
В [`Inject.cs`](Inject.cs) сознательно выставлено `AutomaticRecoveryEnabled = false` и `ConsumerDispatchConcurrency = 1`:
- **`AutomaticRecoveryEnabled = false`:** после сетевого разрыва цикл `while (!stoppingToken.IsCancellationRequested)` в [`CatalogSearchWorker.cs`](CatalogSearchWorker.cs) заново открывает соединение, идемпотентно объявляет топологию (`catalog.search-events` + все retry-очереди + DLQ), создаёт чистый канал с Publisher Confirms и возобновляет подписку.
- **`BasicQos(prefetchCount: 1)` + `ConsumerDispatchConcurrency = 1`:** исключает гонку обработки двух разных ревизий одного товара внутри одного пода и не перегружает память буфером из сотен неподтверждённых сообщений.

### 3. Retry-очереди с TTL вместо `BasicNack(requeue: true)`
Если на битом JSON или при временном рестарте OpenSearch делать `BasicNack(requeue: true)`, брокер мгновенно возвращает то же сообщение обратно в голову очереди тысячи раз в секунду, сжигая 100% CPU и блокируя обработку нормальных событий.
- В `ProductsFlow.Messaging.RabbitMq` при ошибке сообщение публикуется через отдельный подтверждаемый `publisherChannel` (Publisher Confirms) в следующую retry-очередь (`catalog.search-events.retry.5s` → `.retry.30s` → `.retry.2m`) с Dead-Letter Exchange обратно в основную очередь, и только после подтверждения записи брокером оригиналу отправляется `BasicAck`.

---

## Карта паттернов хоста

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Event-Driven Materialized Indexer** | `CatalogSearchWorker.cs`, `CatalogSearchEventProcessor.cs` | Асинхронно поддерживает поисковый индекс OpenSearch без замедления write-команд API. |
| **Deny-by-Default Local Cache** | `CatalogSearchEventProcessor.cs` + `IOwnerSearchStateStore` | Скрывает товары неизвестного владельца до подтверждения от Identity без HTTP-вызовов. |
| **Source-Gen Anti-Corruption Parser** | `CatalogSearchEventJsonContext.cs`, `CatalogSearchEventParser.cs` | Изолирует воркер от изменений формата JSON, ограничивает payload 64 КБ и `MaxDepth = 16`. |
| **Explicit Reconnect Loop** | `CatalogSearchWorker.cs` (`AutomaticRecoveryEnabled = false`) | Детерминированно восстанавливает топологию очередей и каналы Publisher Confirms при сбоях брокера. |
| **Delayed Retry + Dead-Letter Queue** | `CatalogSearchWorkerOptions.RetryStages` + `RabbitMqEventConsumerFactory` | Защищает очередь от hot-loop poison-сообщений и даёт OpenSearch время восстановиться. |
| **Graceful Shutdown** | `BackgroundService` + `stoppingToken` + `IAsyncDisposable` | Корректно отменяет подписку (`BasicCancelAsync`) при `SIGTERM` от Kubernetes, завершая текущее сообщение. |

---

## Конструкции C# и внутреннее устройство .NET в этом хосте

1. **`System.Text.Json` Source Generation по `ReadOnlySpan<byte>`:** `CatalogSearchEventParser` десериализует входящий буфер RabbitMQ `message.Body.Span` напрямую в UTF-8 без промежуточного декодирования в `string` (`Encoding.UTF8.GetString`) и без runtime-рефлексии.
2. **Разделение `CatalogSearchEventProcessor` и `CatalogSearchWorker`:** вся бизнес-маршрутизация событий вынесена в чистый `CatalogSearchEventProcessor` (без зависимости от `IConnectionFactory`), что позволяет покрывать все ветки событий быстрыми unit-тестами без поднятия контейнера RabbitMQ.
3. **`TimeProvider` в `Task.Delay(..., clock, stoppingToken)`:** исключает жёсткую привязку к реальным часам при тестировании задержек переподключения.
4. **`IOptionsMonitor<CatalogSearchWorkerOptions>` + `ValidateOnStart()`:** проверяет схему URI (`amqp`/`amqps`), отсутствие паролей в URL и длину имён retry-очередей (ограничение AMQP ≤ 255 байт UTF-8!) ещё до старта подключения.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **Синхронный HTTP-вызов `Identity` внутри поискового воркера** | Падение `Identity` останавливает индексацию; массовые обновления создают DDoS. | Локальный `IOwnerSearchStateStore` с политикой deny-by-default. |
| **`autoAck: true` или `BasicNack(requeue: true)`** | Потеря событий при падении пода либо бесконечный hot-loop битого JSON. | `autoAck: false`, ACK строго после OpenSearch 2xx, Retry TTL → DLQ. |
| **Совмещение OpenSearch и PostgreSQL Read-Model в одном процессе** | Переиндексация или сбой OpenSearch влияет на задержку витрины Read-Model и мешает независимому HPA. | Выделенный 6-й хост [`Host.ReadModelWorker`](../ProductsFlow.Catalog.Host.ReadModelWorker/README.md). |
| **Подключение Redis-кэша внутри воркера записи** | Бессмысленные TCP-соединения к Redis в процессе, который никогда не читает поиск. | `AddCatalogSearch(enableRedisCache: false)`. |
| **Декодирование `Encoding.UTF8.GetString(body)` перед парсингом JSON** | Лишняя аллокация UTF-16 строки до 64 КБ на каждое сообщение в очереди. | Прямая десериализация `ReadOnlySpan<byte>` через `CatalogSearchEventJsonContext`. |
