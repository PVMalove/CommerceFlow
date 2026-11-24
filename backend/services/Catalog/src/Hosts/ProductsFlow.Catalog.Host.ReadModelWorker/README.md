# ProductsFlow.Catalog.Host.ReadModelWorker — Памятка 6-го хоста (Cross-Service Read-Model Projector)

Выделенный **6-й хост** микросервиса `Catalog`, отвечающий исключительно за материализацию событий **4 независимых микросервисов** (`Catalog`, `Identity`, `Inventory`, `Order`) из RabbitMQ (`catalog.read-model-events`) в кросс-сервисную **PostgreSQL Read-Model БД** (`catalog_product_cards`).

Полностью изолирован по зависимостям и масштабированию: не имеет ссылок на MS SQL Server, OpenSearch, Redis, MinIO или HTTP-клиент `Identity` — зависит только от `Catalog.Application` (проекционные команды), `Catalog.ReadModel.Postgres` и `ProductsFlow.Messaging.RabbitMq`.

---

## Структура хоста

```text
ProductsFlow.Catalog.Host.ReadModelWorker/
├── Program.cs                                             # Изолированный Generic Host (6-й Docker target readmodel-worker)
├── Inject.cs                                              # AddCatalogReadModelWorker: AddCatalogReadModelProjections + ReadModel.Postgres + RabbitMQ
├── CatalogReadModelWorkerOptions.cs                       # RabbitMqAddress/Credentials, QueueName ("catalog.read-model-events"), MetricsPort (9101), RetryStages
├── CatalogReadModelEventJsonContext.cs                    # [JsonSerializable] Source Generator для DTO всех 4 сервисов (MaxDepth = 16)
├── CatalogReadModelEventParser.cs                         # Валидация 64 КБ + разбор product.*.v2, user.*.v1, inventory.*.v1, order.completed.v1 (items[])
├── CatalogReadModelEventProcessor.cs                      # Маршрутизация в CQRS-проекторы (Logging → Metrics → Validation) и ICatalogProductCardProjector
├── CatalogReadModelWorker.cs                              # BackgroundService: подписка на 4 routing patterns, manual ACK, Retry TTL → DLQ
└── CatalogReadModelWorkerLog.cs                           # [LoggerMessage] Source Generator (без учётных данных и тел событий)
```

---

## Жёсткие правила хоста

1. **Полная изоляция графа зависимостей (Minimal Blast Radius):** в [`Inject.cs`](Inject.cs) вызывается узкий метод `AddCatalogReadModelProjections()` вместо полного `AddCatalogReadModelUseCases()`, поэтому этот хост физически не зависит от `IIdentityGateway`, `IProductImageUrlBuilder`, MinIO, OpenSearch и MS SQL Server (доказано тестом `ValidateOnBuild = true`).
2. **Независимое горизонтальное масштабирование (HPA):** благодаря выделенному Deployment (`k8s/deployment-readmodel-worker.yaml`, 2 реплики по умолчанию) всплеск событий остатков `Inventory` или покупок `Order` можно масштабировать независимо от `Host.SearchWorker` и `Host.Api`.
3. **Атомарная идемпотентность на каждом событии:** каждый обработчик выполняет ровно один атомарный `INSERT ... ON CONFLICT DO UPDATE ... WHERE watermark < EXCLUDED` в PostgreSQL Read-Model БД — параллельная работа нескольких реплик воркера полностью безопасна от гонок Read-Modify-Write.
4. **Защита от out-of-order между микросервисами:** если событие `inventory.stock_updated.v1` или `order.completed.v1` пришло раньше `product.created.v2`, PostgreSQL атомарно создаёт скрытый черновик `status = 'pending'`, сохраняя остатки и продажи до прихода снимка `Catalog`.
5. **Ограничение payload 64 КБ + `MaxDepth = 16`:** все входящие сообщения валидируются до десериализации; неподдерживаемые типы событий легально игнорируются (`Ignored = true`), а повреждённые контракты отправляются через Retry TTL в `catalog.read-model-events.dlq`.

---

## Теоретическая основа хоста

### 1. Зачем выделять 6-й хост вместо совмещения с `Host.SearchWorker`
Оба воркера строят read-проекции, но их профили нагрузки и отказов принципиально различаются:
- **`Host.SearchWorker`** пишет в **OpenSearch** (тяжёлая индексация Lucene, массовые `_update_by_query`, zero-downtime alias swap) и читает `IOwnerSearchStateStore` из MS SQL Server.
- **`Host.ReadModelWorker`** пишет в **PostgreSQL Read-Model БД** (`Singleton NpgsqlDataSource`), слушает дополнительно высокочастотные потоки **`inventory.*.v1`** (обновления остатков и резервов) и **`order.completed.v1`** (завершённые заказы) и должен обновлять витрину за миллисекунды, даже если кластер OpenSearch находится на обслуживании!
- Разделение на два независимых хоста с отдельными очередями (`catalog.search-events` vs `catalog.read-model-events`) даёт **полную изоляцию отказов (Bulkhead Pattern)** и независимый контроль ресурсов в Kubernetes.

### 2. Карта подписок на 4 микросервиса (`RoutingKeys`)

| Источник | Routing Key | Разбираемые события | Целевой watermark в `catalog_product_cards` |
|---|---|---|---|
| **`Catalog`** | `product.*.v2` | `created`, `updated`, `activated`, `deactivated`, `deleted`, `image_updated`, `image_deleted` | `catalog_search_revision` |
| **`Identity`** | `user.*.v1` | `registered`, `role_changed`, `activated`, `deactivated`, `deleted` (`password_changed` игнорируется) | `owner_projection_version` |
| **`Inventory`** | `inventory.*.v1` | `stock_updated`, `reserved`, `released` | `inventory_projection_version` |
| **`Order`** | `order.completed.v1` | Одиночный товар либо массив `items[]` (`product_id`, `quantity`) | `order_projection_version` |

### 3. Поведение при многопозиционном заказе (`order.completed.v1` с `items[]`)
Один заказ часто содержит 3–10 разных товаров. [`CatalogReadModelEventParser`](CatalogReadModelEventParser.cs) поддерживает оба wire-формата: плоский `{ product_id, quantity }` и массив `items: [{ product_id, quantity }, ...]`.
- `CatalogReadModelEventProcessor` применяет `ProjectOrderSalesCommand` для каждой позиции с одним и тем же `OrderEventVersion`.
- Если на 3-й позиции из 5 произойдёт сетевой сбой PostgreSQL, сообщение уйдёт в Retry и при повторной доставке первые 2 позиции будут идемпотентно пропущены условием `WHERE order_projection_version < EXCLUDED.order_projection_version` (0 двойного начисления продаж!), а позиции 3..5 успешно применятся!

---

## Карта паттернов хоста

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Dedicated Projector Host (Bulkhead)** | Весь проект `Host.ReadModelWorker` | Изолирует сбои и масштабирование PostgreSQL Read-Model от OpenSearch и API. |
| **Event Fan-In (4 → 1 Materialized View)** | `CatalogReadModelWorker.RoutingKeys` + `CatalogReadModelEventProcessor` | Собирает события 4 сервисов в единую быструю таблицу витрины. |
| **CQRS Decorator Pipeline в воркере** | `AddCatalogReadModelProjections()` (Scrutor Logging → Metrics → Validation) | Проектор получает те же метрики `Meter` и логи `[LoggerMessage]`, что и HTTP-команды. |
| **Source-Gen Multi-Schema Parser** | `CatalogReadModelEventJsonContext.cs`, `CatalogReadModelEventParser.cs` | Парсит контракты 4 сервисов из UTF-8 байт без рефлексии. |
| **At-Least-Once + Idempotent Watermark** | `autoAck: false` + `ON CONFLICT ... WHERE watermark < EXCLUDED` | Гарантирует отсутствие потерь и дублей даже при повторной доставке многопозиционного заказа. |

---

## Конструкции C# и внутреннее устройство .NET в этом хосте

1. **Обобщённая десериализация через `JsonTypeInfo<T>` (`CatalogReadModelEventParser.Deserialize<T>`):** единый generic-метод принимает сгенерированные Roslyn метаданные `CatalogReadModelEventJsonContext.Default.ReadModel*Dto` и парсит `ReadOnlySpan<byte>` с 0 runtime-рефлексии и строгим `MaxDepth = 16`.
2. **Узкая модульная DI-композиция (`AddCatalogReadModelProjections()`):** предотвращает перетаскивание зависимостей read-эндпоинтов (`IIdentityGateway`, `IProductImageUrlBuilder`) в фоновый write-проектор.
3. **Переиспользование доменных Value Objects при разборе `Catalog`-событий:** `ProductId.Create`, `OwnerId.Create`, `ProductName.Create`, `ProductCategory.Create`, `ProductPrice.Create`, `SearchRevision.Create` гарантируют, что испорченное событие никогда не попадёт в витрину.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **Общая очередь с `Host.SearchWorker` для OpenSearch и Read-Model** | Если один консьюмер читает из той же очереди, другой не получит сообщение; при сбое OpenSearch встанет обновление остатков. | Отдельная durable-очередь `catalog.read-model-events` и выделенный 6-й хост. |
| **Регистрация полного `AddCatalogReadModelUseCases()` в воркере** | Тянет в воркер `IIdentityGateway` и `MinIO`, ломая `ValidateOnBuild` и нарушая принцип минимальных привилегий. | Узкий метод `AddCatalogReadModelProjections()` в `Catalog.Application`. |
| **Запись в Read-Model БД напрямую из `Host.Api` (Dual Write)** | Без 2PC создаёт вечный рассинхрон между MS SQL и PostgreSQL при сбоях сети. | Только асинхронная доставка Outbox → RabbitMQ → `Host.ReadModelWorker`. |
| **Инкремент `total_sold_count += delta` без watermark при ретраях** | Повторная доставка `order.completed.v1` завышает счётчик продаж в 2–3 раза. | Условный `ON CONFLICT ... WHERE order_projection_version < EXCLUDED.order_projection_version`. |
